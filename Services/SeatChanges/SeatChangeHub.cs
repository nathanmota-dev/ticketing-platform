using System.Runtime.CompilerServices;
using System.Threading.Channels;
using ticketing_platform.Common.Telemetry;

namespace ticketing_platform.Services.SeatChanges;

/// <summary>An item of the SSE stream: its <c>event:</c> name and the JSON data.</summary>
/// <param name="Type">One of <see cref="SeatStreamEvents"/>.</param>
/// <param name="Data">Serialized as the <c>data:</c> line.</param>
public sealed record SeatStreamItem(string Type, object Data);

/// <summary>The event names of the seat stream.</summary>
public static class SeatStreamEvents
{
    /// <summary>Sent right after the client subscribes: load the seat map now, and apply the changes on top.</summary>
    public const string Ready = "ready";

    /// <summary>A <see cref="SeatChange"/>.</summary>
    public const string Seats = "seats";

    /// <summary>Changes may have been lost (the broker reconnected, or the client was too slow): reload the seat map.</summary>
    public const string Resync = "resync";

    /// <summary>Keeps the connection alive through proxies that close idle ones.</summary>
    public const string Heartbeat = "heartbeat";
}

/// <summary>Why a client is asked to resync (a fixed set, so it can tag a metric).</summary>
public static class SeatStreamResyncReasons
{
    /// <summary>The client fell <see cref="SeatChangeHub.SubscriberBufferSize"/> items behind.</summary>
    public const string SlowClient = "slow_client";

    /// <summary>The instance's connection to the broker came back: changes sent meanwhile never reached it.</summary>
    public const string BrokerReconnected = "broker_reconnected";
}

/// <summary>
/// The SSE clients of this instance, by event. A change reaches the clients of its event; nothing is kept for clients
/// that connect later (they load the seat map). Every client has its own bounded buffer, so a slow one never holds the
/// others back: when its buffer fills, it's emptied and replaced by a <see cref="SeatStreamEvents.Resync"/>.
/// </summary>
public sealed class SeatChangeHub(TicketingMetrics metrics, ILogger<SeatChangeHub> logger)
{
    /// <summary>Items a client can fall behind before it has to resync.</summary>
    public const int SubscriberBufferSize = 256;

    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, SeatChangeSubscription[]> _subscribers = [];

    /// <summary>Clients connected to this instance, of every event.</summary>
    public int SubscriberCount
    {
        get
        {
            lock (_gate)
            {
                return _subscribers.Values.Sum(s => s.Length);
            }
        }
    }

    /// <summary>Starts receiving the changes of the event. Dispose the subscription when the client leaves.</summary>
    public SeatChangeSubscription Subscribe(Guid eventId)
    {
        var subscription = new SeatChangeSubscription(this, eventId);

        lock (_gate)
        {
            _subscribers[eventId] = _subscribers.TryGetValue(eventId, out var current)
                ? [.. current, subscription]
                : [subscription];
        }

        metrics.SeatStreamSubscribed();
        return subscription;
    }

    /// <summary>Sends the change to the clients of its event. Never blocks.</summary>
    public void Dispatch(SeatChange change)
    {
        SeatChangeSubscription[]? subscribers;
        lock (_gate)
        {
            _subscribers.TryGetValue(change.EventId, out subscribers);
        }

        if (subscribers is null)
        {
            return;
        }

        var item = new SeatStreamItem(SeatStreamEvents.Seats, change);
        foreach (var subscriber in subscribers)
        {
            subscriber.Deliver(item);
        }

        metrics.SeatChangeDelivered(subscribers.Length);
    }

    /// <summary>Tells every client of this instance to reload its seat map, because changes may have been lost.</summary>
    /// <param name="reason">Sent to the client and tagged on the metric: one of <see cref="SeatStreamResyncReasons"/>.</param>
    public void ResyncAll(string reason)
    {
        SeatChangeSubscription[] subscribers;
        lock (_gate)
        {
            subscribers = _subscribers.Values.SelectMany(s => s).ToArray();
        }

        foreach (var subscriber in subscribers)
        {
            subscriber.Resync(reason);
        }

        if (subscribers.Length > 0)
        {
            metrics.SeatChangeResync(reason, subscribers.Length);
            logger.LogInformation("Asked {Count} seat stream clients to resync: {Reason}", subscribers.Length, reason);
        }
    }

    internal void Unsubscribe(SeatChangeSubscription subscription)
    {
        lock (_gate)
        {
            if (!_subscribers.TryGetValue(subscription.EventId, out var current))
            {
                return;
            }

            var remaining = current.Where(s => s != subscription).ToArray();
            if (remaining.Length == current.Length)
            {
                return;
            }

            if (remaining.Length == 0)
            {
                _subscribers.Remove(subscription.EventId);
            }
            else
            {
                _subscribers[subscription.EventId] = remaining;
            }
        }

        metrics.SeatStreamUnsubscribed();
    }

    internal void Overflowed() => metrics.SeatChangeResync(SeatStreamResyncReasons.SlowClient, 1);
}

/// <summary>One SSE client of an event. Read it with <see cref="ReadAllAsync"/>; dispose it when the client leaves.</summary>
public sealed class SeatChangeSubscription : IDisposable
{
    private readonly SeatChangeHub _hub;
    private readonly Lock _gate = new();
    private readonly Channel<SeatStreamItem> _channel = Channel.CreateBounded<SeatStreamItem>(
        new BoundedChannelOptions(SeatChangeHub.SubscriberBufferSize)
        {
            // Deliver and Resync also read, to empty the buffer.
            SingleReader = false,
            FullMode = BoundedChannelFullMode.Wait
        });

    internal SeatChangeSubscription(SeatChangeHub hub, Guid eventId)
    {
        _hub = hub;
        EventId = eventId;
    }

    public Guid EventId { get; }

    /// <summary>
    /// The items for this client as they arrive, with a <see cref="SeatStreamEvents.Heartbeat"/> after every
    /// <paramref name="heartbeatInterval"/> without one. Ends when <paramref name="cancellationToken"/> is cancelled
    /// (the client left) or the subscription is disposed.
    /// </summary>
    public async IAsyncEnumerable<SeatStreamItem> ReadAllAsync(
        TimeSpan heartbeatInterval, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            while (true)
            {
                idle.CancelAfter(heartbeatInterval);

                SeatStreamItem? item = null;
                var open = true;
                try
                {
                    item = await _channel.Reader.ReadAsync(idle.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    // Nothing arrived in the interval: a heartbeat, with a new timer (a cancelled one can't be reset).
                    idle.Dispose();
                    idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                }
                catch (ChannelClosedException)
                {
                    open = false;
                }

                if (!open)
                {
                    yield break;
                }

                yield return item ?? new SeatStreamItem(SeatStreamEvents.Heartbeat, new { });
            }
        }
        finally
        {
            idle.Dispose();
        }
    }

    internal void Deliver(SeatStreamItem item)
    {
        lock (_gate)
        {
            if (_channel.Writer.TryWrite(item))
            {
                return;
            }

            // Too far behind: whatever is buffered is useless once the client reloads the map.
            while (_channel.Reader.TryRead(out _))
            {
            }

            _channel.Writer.TryWrite(new SeatStreamItem(SeatStreamEvents.Resync, new { reason = SeatStreamResyncReasons.SlowClient }));
        }

        _hub.Overflowed();
    }

    internal void Resync(string reason)
    {
        lock (_gate)
        {
            while (_channel.Reader.TryRead(out _))
            {
            }

            _channel.Writer.TryWrite(new SeatStreamItem(SeatStreamEvents.Resync, new { reason }));
        }
    }

    public void Dispose()
    {
        _channel.Writer.TryComplete();
        _hub.Unsubscribe(this);
    }
}
