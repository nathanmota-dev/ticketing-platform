using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using ticketing_platform.Common.Telemetry;
using ticketing_platform.DTOs;
using ticketing_platform.Services.SeatChanges;
using TicketingPlatform.Tests.Common;

namespace TicketingPlatform.Tests.Integration;

/// <summary>
/// The seat changes through a real RabbitMQ: the fanout exchange reaches every instance, each instance has its own
/// queue (checked in the management API), and a dropped connection comes back and asks the clients to resync. Every
/// "instance" here is what one API process runs: the hub, the publisher and the two workers.
/// </summary>
public class RabbitMqSeatChangesTests(RabbitMqFixture broker) : IClassFixture<RabbitMqFixture>, IAsyncLifetime
{
    private static readonly TimeSpan NoHeartbeat = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly TestMeterFactory _meterFactory = new();
    private readonly List<Instance> _instances = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var instance in _instances)
        {
            await instance.StopAsync();
        }

        _meterFactory.Dispose();
    }

    /// <summary>One API instance with Features:RabbitMq on, started and consuming its queue.</summary>
    private sealed class Instance(RabbitMqSettings settings, TicketingMetrics metrics)
    {
        public SeatChangeHub Hub { get; } = new(metrics, NullLogger<SeatChangeHub>.Instance);
        public RabbitMqSeatChangePublisher Publisher { get; } = new(metrics);
        public SeatChangeConsumer Consumer { get; private set; } = null!;
        private SeatChangeForwarder _forwarder = null!;

        public async Task StartAsync()
        {
            var options = Options.Create(settings);
            Consumer = new SeatChangeConsumer(Hub, options, metrics, NullLogger<SeatChangeConsumer>.Instance);
            _forwarder = new SeatChangeForwarder(Publisher, options, metrics, NullLogger<SeatChangeForwarder>.Instance);

            await Consumer.StartAsync(CancellationToken.None);
            await _forwarder.StartAsync(CancellationToken.None);
            await Consumer.Consuming.WaitAsync(Wait);
        }

        public async Task StopAsync()
        {
            await _forwarder.StopAsync(CancellationToken.None);
            await Consumer.StopAsync(CancellationToken.None);
        }
    }

    private async Task<Instance> StartInstanceAsync(TicketingMetrics? metrics = null)
    {
        var instance = new Instance(broker.Settings(), metrics ?? new TicketingMetrics(_meterFactory));
        _instances.Add(instance);
        await instance.StartAsync();
        return instance;
    }

    private static SeatChange Change(Guid eventId, SeatAvailability status = SeatAvailability.Taken) =>
        new(eventId, DateTime.UtcNow, [new SeatChangeItem(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), status)]);

    /// <summary>The next item a client of the instance gets, or fails the test after a while.</summary>
    private static Func<Task<SeatStreamItem>> Reader(SeatChangeSubscription subscription)
    {
        var items = subscription.ReadAllAsync(NoHeartbeat).GetAsyncEnumerator();
        return async () =>
        {
            Assert.True(await items.MoveNextAsync().AsTask().WaitAsync(Wait));
            return items.Current;
        };
    }

    [DockerFact]
    public async Task Fanout_DeliversAChange_ToTheClientsOfEveryInstance()
    {
        var (a, b) = (await StartInstanceAsync(), await StartInstanceAsync());
        var eventId = Guid.NewGuid();
        using var clientOfA = a.Hub.Subscribe(eventId);
        using var clientOfB = b.Hub.Subscribe(eventId);
        var change = Change(eventId);

        a.Publisher.Publish(change);

        foreach (var client in new[] { clientOfA, clientOfB })
        {
            var item = await Reader(client)();
            Assert.Equal(SeatStreamEvents.Seats, item.Type);
            var received = Assert.IsType<SeatChange>(item.Data);
            Assert.Equal(change.EventId, received.EventId);
            Assert.Equal(change.Seats, received.Seats);
        }
    }

    [DockerFact]
    public async Task Fanout_KeepsTheOrderOfTheChanges_OfOneInstance()
    {
        var (a, b) = (await StartInstanceAsync(), await StartInstanceAsync());
        var eventId = Guid.NewGuid();
        using var clientOfB = b.Hub.Subscribe(eventId);
        var changes = Enumerable.Range(0, 50)
            .Select(i => Change(eventId, i % 2 == 0 ? SeatAvailability.Taken : SeatAvailability.Available))
            .ToList();

        changes.ForEach(a.Publisher.Publish);

        var next = Reader(clientOfB);
        foreach (var change in changes)
        {
            Assert.Equal(change.Seats, Assert.IsType<SeatChange>((await next()).Data).Seats);
        }
    }

    [DockerFact]
    public async Task EachInstance_HasItsOwnQueue_BoundToTheExchange_ThatGoesAwayWithIt()
    {
        var (a, b) = (await StartInstanceAsync(), await StartInstanceAsync());
        Assert.NotEqual(a.Consumer.QueueName, b.Consumer.QueueName);

        foreach (var instance in new[] { a, b })
        {
            var queue = await broker.GetQueueAsync(instance.Consumer.QueueName);
            Assert.NotNull(queue);
            Assert.True(queue.Value.GetProperty("exclusive").GetBoolean());
            Assert.True(queue.Value.GetProperty("auto_delete").GetBoolean());
            Assert.False(queue.Value.GetProperty("durable").GetBoolean());

            var arguments = queue.Value.GetProperty("arguments");
            Assert.Equal(30_000, arguments.GetProperty("x-message-ttl").GetInt64());
            Assert.Equal(10_000, arguments.GetProperty("x-max-length").GetInt64());
            Assert.Equal("drop-head", arguments.GetProperty("x-overflow").GetString());

            Assert.Equal([RabbitMqTopology.SeatChangesExchange], await broker.GetQueueSourcesAsync(instance.Consumer.QueueName));
        }

        await a.StopAsync();
        _instances.Remove(a);

        await broker.WaitUntilQueueIsGoneAsync(a.Consumer.QueueName);
        Assert.NotNull(await broker.GetQueueAsync(b.Consumer.QueueName));
    }

    [DockerFact]
    public async Task Consumer_ComesBackAfterTheConnectionDrops_AndAsksItsClientsToResync()
    {
        var a = await StartInstanceAsync();
        var eventId = Guid.NewGuid();
        using var client = a.Hub.Subscribe(eventId);
        var next = Reader(client);

        await broker.CloseConnectionAsync(a.Consumer.ConnectionName);

        // The client library reconnects and declares the exclusive queue again (the broker deleted it with the
        // connection); the clients reload the map, since whatever was sent meanwhile is gone.
        var resync = await next();
        Assert.Equal(SeatStreamEvents.Resync, resync.Type);

        var change = Change(eventId);
        a.Publisher.Publish(change);
        Assert.Equal(change.Seats, Assert.IsType<SeatChange>((await next()).Data).Seats);
    }

    [DockerFact]
    public async Task Trace_OfTheRequest_ReachesThePublishAndTheReceiveOfEveryInstance()
    {
        var spans = new System.Collections.Concurrent.ConcurrentBag<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == SeatChangeForwarder.ActivitySourceName ||
                                       source.Name.StartsWith("RabbitMQ.Client", StringComparison.Ordinal),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Add
        };
        ActivitySource.AddActivityListener(listener);

        var (a, b) = (await StartInstanceAsync(), await StartInstanceAsync());
        var eventId = Guid.NewGuid();
        using var clientOfB = b.Hub.Subscribe(eventId);

        // Stands for the POST /api/bookings span.
        using var requestSource = new ActivitySource("test.request");
        using var requestListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "test.request",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(requestListener);
        ActivityTraceId traceId;
        using (var request = requestSource.StartActivity("POST /api/bookings"))
        {
            traceId = request!.TraceId;
            a.Publisher.Publish(Change(eventId));
        }

        await Reader(clientOfB)();

        var deadline = DateTime.UtcNow.Add(Wait);
        while (spans.Count(s => s.TraceId == traceId && s.Kind == ActivityKind.Consumer) < 2)
        {
            Assert.True(DateTime.UtcNow < deadline, "The receive spans never joined the request's trace.");
            await Task.Delay(50);
        }

        Assert.Contains(spans, s => s.TraceId == traceId && s.Kind == ActivityKind.Producer);
    }

    [DockerFact]
    public async Task Consumer_DropsAnUnreadableMessage_AndKeepsConsuming()
    {
        var metrics = new TicketingMetrics(_meterFactory);
        using var dropped = new MetricCollector<long>(_meterFactory, TicketingMetrics.MeterName, "ticketing.seat_changes.dropped");
        var a = await StartInstanceAsync(metrics);
        var eventId = Guid.NewGuid();
        using var client = a.Hub.Subscribe(eventId);

        var factory = broker.Settings().CreateConnectionFactory("test publisher");
        await using (var connection = await factory.CreateConnectionAsync())
        await using (var channel = await connection.CreateChannelAsync())
        {
            await channel.BasicPublishAsync(
                RabbitMqTopology.SeatChangesExchange, string.Empty, Encoding.UTF8.GetBytes("not json"));
        }

        var change = Change(eventId);
        a.Publisher.Publish(change);

        Assert.Equal(change.Seats, Assert.IsType<SeatChange>((await Reader(client)()).Data).Seats);
        var drop = Assert.Single(dropped.GetMeasurementSnapshot());
        Assert.Equal(SeatChangeDropReasons.InvalidMessage, drop.Tags["reason"]);
    }
}
