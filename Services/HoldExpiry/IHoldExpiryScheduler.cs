namespace ticketing_platform.Services.HoldExpiry;

/// <summary>
/// Schedules the proactive expiry of a booking's hold: when the hold runs out, the booking is expired (if it's still
/// pending) and its seats are announced as free. Called after the reserve commits. Best effort: it never throws or
/// waits, and a schedule that's lost only leaves the booking to the lazy expiration (<see cref="BookingHolds"/>).
/// </summary>
public interface IHoldExpiryScheduler
{
    void Schedule(Guid bookingId);
}

/// <summary>
/// With <c>Features:RabbitMq</c> off: nothing is scheduled, and a booking whose hold ran out is expired lazily, when
/// someone reads or changes it. The tickets are free anyway, because the reserve takes a hold that ran out.
/// </summary>
public sealed class NoOpHoldExpiryScheduler : IHoldExpiryScheduler
{
    public void Schedule(Guid bookingId)
    {
    }
}
