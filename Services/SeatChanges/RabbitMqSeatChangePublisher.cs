using System.Diagnostics;
using System.Threading.Channels;
using ticketing_platform.Common.Telemetry;

namespace ticketing_platform.Services.SeatChanges;

/// <summary>
/// Queues the change in memory for <see cref="SeatChangeForwarder"/>, which publishes it to the <c>seat-changes</c>
/// fanout exchange. The request never waits on the broker: when the buffer is full (the broker is down or slow), the
/// change is dropped and counted. It isn't handed to this instance's clients here: it comes back through the
/// instance's own queue, like on every other instance.
/// </summary>
public sealed class RabbitMqSeatChangePublisher(TicketingMetrics metrics) : ISeatChangePublisher
{
    /// <summary>Changes waiting to be published before new ones are dropped.</summary>
    public const int BufferSize = 1024;

    private readonly Channel<PendingSeatChange> _buffer = Channel.CreateBounded<PendingSeatChange>(
        new BoundedChannelOptions(BufferSize) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });

    /// <summary>What <see cref="SeatChangeForwarder"/> publishes.</summary>
    public ChannelReader<PendingSeatChange> Pending => _buffer.Reader;

    public void Publish(SeatChange change)
    {
        // The request's trace goes along, so the publish (in the worker) is part of it.
        if (_buffer.Writer.TryWrite(new PendingSeatChange(change, Activity.Current?.Context ?? default)))
        {
            metrics.SeatChangePublished();
            return;
        }

        metrics.SeatChangeDropped(SeatChangeDropReasons.BufferFull);
    }
}

/// <summary>A change waiting to be published, with the trace of the request that made it.</summary>
public sealed record PendingSeatChange(SeatChange Change, ActivityContext Trace);

/// <summary>Why a seat change was lost (a fixed set, so it can tag a metric).</summary>
public static class SeatChangeDropReasons
{
    public const string BufferFull = "buffer_full";
    public const string BrokerUnavailable = "broker_unavailable";
    public const string InvalidMessage = "invalid_message";
}
