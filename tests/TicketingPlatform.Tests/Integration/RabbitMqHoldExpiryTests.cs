using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using ticketing_platform.Common.Telemetry;
using ticketing_platform.Services;
using ticketing_platform.Services.HoldExpiry;
using ticketing_platform.Services.SeatChanges;
using TicketingPlatform.Tests.Common;

namespace TicketingPlatform.Tests.Integration;

/// <summary>
/// The hold expiry through a real RabbitMQ: a schedule waits in the waiting queue for the hold (here 0 min plus a 1 s
/// grace), dead-letters into the shared <c>hold-expiry</c> queue, and reaches the handler of exactly one instance. The
/// handler is a fake that records the bookings; what it does with them is in HoldExpiryHandlerTests and
/// RowLevelSecurityTests. The queues are durable and shared by the tests of the class, so each test only looks at its
/// own booking ids.
/// </summary>
public class RabbitMqHoldExpiryTests(RabbitMqFixture broker) : IClassFixture<RabbitMqFixture>, IAsyncLifetime
{
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);
    private static readonly string WaitQueue = HoldExpiryTopology.WaitQueueName(Grace);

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

    /// <summary>A fake handler: records every attempt, and fails the ones <see cref="Fail"/> says.</summary>
    private sealed class RecordingHandler : IHoldExpiryHandler
    {
        public ConcurrentDictionary<Guid, int> Attempts { get; } = new();
        public ConcurrentQueue<Guid> Handled { get; } = new();

        /// <summary>Whether the attempt (1 for the first) of the booking fails.</summary>
        public Func<Guid, int, bool> Fail { get; set; } = (_, _) => false;

        public Task<HoldExpiryOutcome> HandleAsync(Guid bookingId, CancellationToken cancellationToken)
        {
            var attempt = Attempts.AddOrUpdate(bookingId, 1, (_, n) => n + 1);
            if (Fail(bookingId, attempt))
            {
                throw new InvalidOperationException("database down");
            }

            Handled.Enqueue(bookingId);
            return Task.FromResult(HoldExpiryOutcome.Expired);
        }
    }

    /// <summary>One API instance with Features:RabbitMq on: the scheduler and the two workers.</summary>
    private sealed class Instance(RabbitMqSettings settings, TicketingMetrics metrics)
    {
        private ServiceProvider _services = null!;
        private bool _consuming;

        public RecordingHandler Handler { get; } = new();
        public RabbitMqHoldExpiryScheduler Scheduler { get; } = new(metrics);
        public HoldExpiryForwarder Forwarder { get; private set; } = null!;
        public HoldExpiryConsumer Consumer { get; private set; } = null!;

        public async Task StartAsync(bool consume)
        {
            var services = new ServiceCollection();
            services.AddScoped<IHoldExpiryHandler>(_ => Handler);
            _services = services.BuildServiceProvider();

            var options = Options.Create(settings);
            var booking = Options.Create(new BookingSettings { HoldMinutes = 0 });
            Forwarder = new HoldExpiryForwarder(Scheduler, options, booking, metrics, NullLogger<HoldExpiryForwarder>.Instance);
            Consumer = new HoldExpiryConsumer(
                _services.GetRequiredService<IServiceScopeFactory>(), options, booking, metrics,
                NullLogger<HoldExpiryConsumer>.Instance)
            {
                RetryDelay = TimeSpan.FromMilliseconds(100)
            };

            await Forwarder.StartAsync(CancellationToken.None);
            if (consume)
            {
                await StartConsumingAsync();
            }
        }

        public async Task StartConsumingAsync()
        {
            _consuming = true;
            await Consumer.StartAsync(CancellationToken.None);
            await Consumer.Consuming.WaitAsync(Wait);
        }

        public async Task StopAsync()
        {
            await Forwarder.StopAsync(CancellationToken.None);
            if (_consuming)
            {
                await Consumer.StopAsync(CancellationToken.None);
            }

            await _services.DisposeAsync();
        }
    }

    private async Task<Instance> StartInstanceAsync(bool consume = true, TicketingMetrics? metrics = null)
    {
        var instance = new Instance(broker.Settings(holdExpiryGrace: Grace), metrics ?? new TicketingMetrics(_meterFactory));
        _instances.Add(instance);
        await instance.StartAsync(consume);
        return instance;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string because)
    {
        var deadline = DateTime.UtcNow.Add(Wait);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, because);
            await Task.Delay(50);
        }
    }

    [DockerFact]
    public async Task Schedule_ReachesTheHandler_AfterTheDelay()
    {
        var a = await StartInstanceAsync();
        var bookingId = Guid.NewGuid();
        var elapsed = Stopwatch.StartNew();

        a.Scheduler.Schedule(bookingId);

        await WaitUntilAsync(() => a.Handler.Handled.Contains(bookingId), "The hold expiry never reached the handler.");
        Assert.True(elapsed.Elapsed >= Grace - TimeSpan.FromMilliseconds(50), $"It arrived after {elapsed.Elapsed}.");
    }

    [DockerFact]
    public async Task Topology_IsADurableWaitingQueue_DeadLetteringIntoTheSharedQueue()
    {
        await StartInstanceAsync();

        var wait = await broker.GetQueueAsync(WaitQueue);
        Assert.NotNull(wait);
        Assert.True(wait.Value.GetProperty("durable").GetBoolean());
        Assert.False(wait.Value.GetProperty("exclusive").GetBoolean());
        var arguments = wait.Value.GetProperty("arguments");
        Assert.Equal(1_000, arguments.GetProperty("x-message-ttl").GetInt64());
        Assert.Equal(HoldExpiryTopology.Exchange, arguments.GetProperty("x-dead-letter-exchange").GetString());
        Assert.Empty(await broker.GetQueueSourcesAsync(WaitQueue));

        var shared = await broker.GetQueueAsync(HoldExpiryTopology.Queue);
        Assert.NotNull(shared);
        Assert.True(shared.Value.GetProperty("durable").GetBoolean());
        Assert.False(shared.Value.GetProperty("exclusive").GetBoolean());
        Assert.Equal([HoldExpiryTopology.Exchange], await broker.GetQueueSourcesAsync(HoldExpiryTopology.Queue));
    }

    [DockerFact]
    public async Task SharedQueue_HandsEachBooking_ToOneInstanceOnly()
    {
        var (a, b) = (await StartInstanceAsync(), await StartInstanceAsync());
        var bookingIds = Enumerable.Range(0, 40).Select(_ => Guid.NewGuid()).ToList();

        bookingIds.ForEach(a.Scheduler.Schedule);

        List<Guid> HandledByAny() => [.. a.Handler.Handled.Concat(b.Handler.Handled).Where(bookingIds.Contains)];
        await WaitUntilAsync(() => HandledByAny().Count >= bookingIds.Count, "Not every hold expiry was handled.");
        await Task.Delay(500);

        Assert.Equal(bookingIds.Order(), HandledByAny().Order());
        Assert.Contains(a.Handler.Handled, bookingIds.Contains);
        Assert.Contains(b.Handler.Handled, bookingIds.Contains);
    }

    [DockerFact]
    public async Task Schedule_WaitsInTheBroker_UntilAConsumerComes()
    {
        var a = await StartInstanceAsync(consume: false);
        var bookingId = Guid.NewGuid();

        a.Scheduler.Schedule(bookingId);
        // Past the delay: the message already left the waiting queue for the shared one, where nobody reads it yet.
        await Task.Delay(Grace * 3);
        Assert.Empty(a.Handler.Attempts);

        await a.StartConsumingAsync();

        await WaitUntilAsync(() => a.Handler.Handled.Contains(bookingId), "The waiting hold expiry was never handled.");
    }

    [DockerFact]
    public async Task Handler_ThatFailsOnce_GetsTheMessageAgain()
    {
        var metrics = new TicketingMetrics(_meterFactory);
        using var dropped = new MetricCollector<long>(_meterFactory, TicketingMetrics.MeterName, "ticketing.hold_expiry.dropped");
        var a = await StartInstanceAsync(metrics: metrics);
        var bookingId = Guid.NewGuid();
        a.Handler.Fail = (id, attempt) => id == bookingId && attempt == 1;

        a.Scheduler.Schedule(bookingId);

        await WaitUntilAsync(() => a.Handler.Handled.Contains(bookingId), "The retried hold expiry was never handled.");
        Assert.Equal(2, a.Handler.Attempts[bookingId]);
        Assert.Empty(dropped.GetMeasurementSnapshot());
    }

    [DockerFact]
    public async Task Handler_ThatFailsTwice_DropsTheMessage()
    {
        var metrics = new TicketingMetrics(_meterFactory);
        using var dropped = new MetricCollector<long>(_meterFactory, TicketingMetrics.MeterName, "ticketing.hold_expiry.dropped");
        var a = await StartInstanceAsync(metrics: metrics);
        var bookingId = Guid.NewGuid();
        a.Handler.Fail = (id, _) => id == bookingId;

        a.Scheduler.Schedule(bookingId);

        await WaitUntilAsync(() => dropped.GetMeasurementSnapshot().Count > 0, "The failing hold expiry was never dropped.");
        Assert.Equal(HoldExpiryDropReasons.Failed, Assert.Single(dropped.GetMeasurementSnapshot()).Tags["reason"]);
        await Task.Delay(500);
        Assert.Equal(2, a.Handler.Attempts[bookingId]);
    }

    [DockerFact]
    public async Task Consumer_DropsAnUnreadableMessage_AndKeepsConsuming()
    {
        var metrics = new TicketingMetrics(_meterFactory);
        using var dropped = new MetricCollector<long>(_meterFactory, TicketingMetrics.MeterName, "ticketing.hold_expiry.dropped");
        var a = await StartInstanceAsync(metrics: metrics);

        var factory = broker.Settings().CreateConnectionFactory("test publisher");
        await using (var connection = await factory.CreateConnectionAsync())
        await using (var channel = await connection.CreateChannelAsync())
        {
            await channel.BasicPublishAsync(HoldExpiryTopology.Exchange, string.Empty, Encoding.UTF8.GetBytes("not json"));
        }

        var bookingId = Guid.NewGuid();
        a.Scheduler.Schedule(bookingId);

        await WaitUntilAsync(() => a.Handler.Handled.Contains(bookingId), "The consumer stopped after the unreadable message.");
        Assert.Equal(HoldExpiryDropReasons.InvalidMessage, Assert.Single(dropped.GetMeasurementSnapshot()).Tags["reason"]);
    }
}
