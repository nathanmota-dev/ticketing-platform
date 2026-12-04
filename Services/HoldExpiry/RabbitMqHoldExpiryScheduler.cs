using System.Diagnostics;
using System.Threading.Channels;
using ticketing_platform.Common.Telemetry;

namespace ticketing_platform.Services.HoldExpiry;

/// <summary>
/// Queues the booking in memory for <see cref="HoldExpiryForwarder"/>, which publishes it to the waiting queue. The
/// reserve never waits on the broker: when the buffer is full (the broker is down or slow), the schedule is dropped and
/// counted, and the lazy expiration covers that booking.
/// </summary>
public sealed class RabbitMqHoldExpiryScheduler(TicketingMetrics metrics) : IHoldExpiryScheduler
{
    /// <summary>Schedules waiting to be published before new ones are dropped.</summary>
    public const int BufferSize = 1024;

    private readonly Channel<PendingHoldExpiry> _buffer = Channel.CreateBounded<PendingHoldExpiry>(
        new BoundedChannelOptions(BufferSize) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });

    /// <summary>What <see cref="HoldExpiryForwarder"/> publishes.</summary>
    public ChannelReader<PendingHoldExpiry> Pending => _buffer.Reader;

    public void Schedule(Guid bookingId)
    {
        // The request's trace goes along, so the publish (in the worker) is part of it.
        if (_buffer.Writer.TryWrite(new PendingHoldExpiry(bookingId, Activity.Current?.Context ?? default)))
        {
            metrics.HoldExpiryScheduled();
            return;
        }

        metrics.HoldExpiryDropped(HoldExpiryDropReasons.BufferFull);
    }
}

/// <summary>A schedule waiting to be published, with the trace of the reserve that made it.</summary>
public sealed record PendingHoldExpiry(Guid BookingId, ActivityContext Trace);
