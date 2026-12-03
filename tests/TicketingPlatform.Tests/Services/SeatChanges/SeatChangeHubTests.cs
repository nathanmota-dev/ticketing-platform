using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using ticketing_platform.Common.Telemetry;
using ticketing_platform.DTOs;
using ticketing_platform.Services.SeatChanges;
using TicketingPlatform.Tests.Common;

namespace TicketingPlatform.Tests.Services.SeatChanges;

/// <summary>How this instance hands the seat changes to its SSE clients.</summary>
public class SeatChangeHubTests : IDisposable
{
    private static readonly TimeSpan NoHeartbeat = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    private readonly TestMeterFactory _meterFactory = new();
    private readonly TicketingMetrics _metrics;
    private readonly SeatChangeHub _hub;

    public SeatChangeHubTests()
    {
        _metrics = new TicketingMetrics(_meterFactory);
        _hub = new SeatChangeHub(_metrics, NullLogger<SeatChangeHub>.Instance);
    }

    public void Dispose() => _meterFactory.Dispose();

    private MetricCollector<long> Counter(string name) => new(_meterFactory, TicketingMetrics.MeterName, name);

    private static long Total(MetricCollector<long> counter) => counter.GetMeasurementSnapshot().Sum(m => m.Value);

    private static SeatChange Change(Guid eventId) =>
        new(eventId, DateTime.UtcNow,
            [new SeatChangeItem(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), SeatAvailability.Taken)]);

    /// <summary>Reads the client's stream; each call returns its next item, or fails the test after a few seconds.</summary>
    private static Func<Task<SeatStreamItem>> Reader(SeatChangeSubscription subscription, TimeSpan heartbeat)
    {
        var items = subscription.ReadAllAsync(heartbeat).GetAsyncEnumerator();
        return async () =>
        {
            Assert.True(await items.MoveNextAsync().AsTask().WaitAsync(Wait));
            return items.Current;
        };
    }

    // ---- Dispatch ----

    [Fact]
    public async Task Dispatch_ReachesEveryClientOfTheEvent_AndNoOther()
    {
        var eventId = Guid.NewGuid();
        using var first = _hub.Subscribe(eventId);
        using var second = _hub.Subscribe(eventId);
        using var otherEvent = _hub.Subscribe(Guid.NewGuid());
        using var delivered = Counter("ticketing.seat_changes.delivered");
        var change = Change(eventId);

        _hub.Dispatch(change);

        foreach (var subscription in new[] { first, second })
        {
            var item = await Reader(subscription, NoHeartbeat)();
            Assert.Equal(SeatStreamEvents.Seats, item.Type);
            Assert.Same(change, item.Data);
        }

        var otherRead = otherEvent.ReadAllAsync(NoHeartbeat).GetAsyncEnumerator().MoveNextAsync().AsTask();
        await Task.WhenAny(otherRead, Task.Delay(100));
        Assert.False(otherRead.IsCompleted);
        Assert.Equal(2, Total(delivered));
    }

    [Fact]
    public void Dispatch_DoesNothing_WithoutClients()
    {
        using var delivered = Counter("ticketing.seat_changes.delivered");

        _hub.Dispatch(Change(Guid.NewGuid()));

        Assert.Equal(0, Total(delivered));
    }

    [Fact]
    public async Task Dispatch_KeepsTheOrderOfTheChanges()
    {
        var eventId = Guid.NewGuid();
        using var subscription = _hub.Subscribe(eventId);
        var changes = Enumerable.Range(0, 10).Select(_ => Change(eventId)).ToList();

        changes.ForEach(_hub.Dispatch);

        var next = Reader(subscription, NoHeartbeat);
        foreach (var change in changes)
        {
            Assert.Same(change, (await next()).Data);
        }
    }

    // ---- Subscribe / Dispose ----

    [Fact]
    public async Task Dispose_RemovesTheClient_AndEndsItsStream()
    {
        var eventId = Guid.NewGuid();
        using var clients = Counter("ticketing.seat_stream.clients");
        var subscription = _hub.Subscribe(eventId);
        using var other = _hub.Subscribe(eventId);
        Assert.Equal(2, _hub.SubscriberCount);

        var items = subscription.ReadAllAsync(NoHeartbeat).GetAsyncEnumerator();
        subscription.Dispose();
        subscription.Dispose();

        Assert.False(await items.MoveNextAsync().AsTask().WaitAsync(Wait));
        Assert.Equal(1, _hub.SubscriberCount);
        // +1 +1 -1: disposing twice counts once.
        Assert.Equal(1, Total(clients));
    }

    [Fact]
    public async Task ReadAll_Ends_WhenTheClientLeaves()
    {
        using var subscription = _hub.Subscribe(Guid.NewGuid());
        using var left = new CancellationTokenSource();
        var items = subscription.ReadAllAsync(NoHeartbeat, left.Token).GetAsyncEnumerator();
        var read = items.MoveNextAsync().AsTask();

        await left.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.WaitAsync(Wait));
    }

    // ---- Heartbeat ----

    [Fact]
    public async Task ReadAll_SendsHeartbeats_WhileNothingHappens_AndTheChangesInBetween()
    {
        var eventId = Guid.NewGuid();
        using var subscription = _hub.Subscribe(eventId);
        var next = Reader(subscription, TimeSpan.FromMilliseconds(50));

        Assert.Equal(SeatStreamEvents.Heartbeat, (await next()).Type);
        Assert.Equal(SeatStreamEvents.Heartbeat, (await next()).Type);

        _hub.Dispatch(Change(eventId));

        // A heartbeat may already be on its way; the change comes right after it at the latest.
        var item = await next();
        if (item.Type == SeatStreamEvents.Heartbeat)
        {
            item = await next();
        }

        Assert.Equal(SeatStreamEvents.Seats, item.Type);
    }

    // ---- Resync ----

    [Fact]
    public async Task SlowClient_GetsOneResync_InsteadOfTheBacklog()
    {
        var eventId = Guid.NewGuid();
        using var slow = _hub.Subscribe(eventId);
        using var resyncs = Counter("ticketing.seat_stream.resyncs");

        for (var i = 0; i <= SeatChangeHub.SubscriberBufferSize; i++)
        {
            _hub.Dispatch(Change(eventId));
        }

        var latest = Change(eventId);
        _hub.Dispatch(latest);

        var next = Reader(slow, NoHeartbeat);
        var resync = await next();
        Assert.Equal(SeatStreamEvents.Resync, resync.Type);
        Assert.Equal(SeatStreamResyncReasons.SlowClient, resync.Data.GetType().GetProperty("reason")!.GetValue(resync.Data));
        // What arrived after the resync still counts: the client applies it on top of the reloaded map.
        Assert.Same(latest, (await next()).Data);
        Assert.Equal(1, Total(resyncs));
    }

    [Fact]
    public async Task ResyncAll_TellsEveryClient_AndDropsWhatTheyHadNotRead()
    {
        var eventId = Guid.NewGuid();
        using var first = _hub.Subscribe(eventId);
        using var second = _hub.Subscribe(Guid.NewGuid());
        _hub.Dispatch(Change(eventId));
        using var resyncs = Counter("ticketing.seat_stream.resyncs");

        _hub.ResyncAll(SeatStreamResyncReasons.BrokerReconnected);

        foreach (var subscription in new[] { first, second })
        {
            Assert.Equal(SeatStreamEvents.Resync, (await Reader(subscription, NoHeartbeat)()).Type);
        }

        Assert.Equal(2, Total(resyncs));
    }

    // ---- InMemorySeatChangePublisher ----

    [Fact]
    public async Task InMemoryPublisher_HandsTheChangeToThisInstancesClients()
    {
        var eventId = Guid.NewGuid();
        using var subscription = _hub.Subscribe(eventId);
        using var published = Counter("ticketing.seat_changes.published");
        var publisher = new InMemorySeatChangePublisher(_hub, _metrics);
        var change = Change(eventId);

        publisher.Publish(change);

        Assert.Same(change, (await Reader(subscription, NoHeartbeat)()).Data);
        Assert.Equal(1, Total(published));
    }

    // ---- SeatChange ----

    [Fact]
    public void ForSeats_KeepsOnlyTheSeats_OrIsNullWithoutAny()
    {
        var eventId = Guid.NewGuid();
        var (sectionId, seatId, ticketId) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        var change = SeatChange.ForSeats(
            eventId, DateTime.UtcNow, [(ticketId, sectionId, seatId), (Guid.NewGuid(), Guid.NewGuid(), null)],
            SeatAvailability.Available);

        Assert.Equal([new SeatChangeItem(sectionId, seatId, ticketId, SeatAvailability.Available)], change!.Seats);
        Assert.Null(SeatChange.ForSeats(
            eventId, DateTime.UtcNow, [(Guid.NewGuid(), Guid.NewGuid(), null)], SeatAvailability.Taken));
    }

    [Fact]
    public void SeatChange_IsJsonWithTheApisNames_AndReadsBack()
    {
        var change = Change(Guid.NewGuid());

        var json = System.Text.Json.JsonSerializer.Serialize(change, SeatChange.JsonOptions);
        var back = System.Text.Json.JsonSerializer.Deserialize<SeatChange>(json, SeatChange.JsonOptions)!;

        Assert.Contains("\"eventId\"", json);
        Assert.Contains("\"status\":\"taken\"", json);
        Assert.Equal(change.EventId, back.EventId);
        Assert.Equal(change.Seats, back.Seats);
    }
}
