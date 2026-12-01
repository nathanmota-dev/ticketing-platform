namespace ticketing_platform.Services.Locking;

/// <summary>What happened when a reserve tried to lock its seats.</summary>
public enum TicketLockResult
{
    /// <summary>Every ticket is now locked by this reserve.</summary>
    Acquired,

    /// <summary>Another reserve holds at least one of the tickets; none was locked.</summary>
    Taken,

    /// <summary>The lock store couldn't be reached. The reserve goes on and PostgreSQL alone decides (fail open).</summary>
    Unavailable
}

/// <summary>
/// The ticket lock in front of the database: a reserve locks its seat tickets for the hold, so users who lose the race
/// for the same seat are refused without touching PostgreSQL. It only filters: the conditional update in the database
/// still decides who gets the ticket, so a lost or missing lock never sells a ticket twice.
/// </summary>
public interface ITicketLockService
{
    /// <summary>
    /// Locks every ticket for <paramref name="booking"/> during <paramref name="ttl"/>, or none of them when another
    /// booking holds any. Never throws for the lock store being down: answers <see cref="TicketLockResult.Unavailable"/>.
    /// </summary>
    Task<TicketLockResult> TryAcquireAsync(IReadOnlyCollection<Guid> ticketIds, TicketLockOwner booking, TimeSpan ttl);

    /// <summary>
    /// Unlocks the tickets <paramref name="booking"/> still holds; a lock that expired and was taken by another
    /// booking is left alone. Best effort: the TTL removes whatever this misses.
    /// </summary>
    Task ReleaseAsync(IReadOnlyCollection<Guid> ticketIds, TicketLockOwner booking);
}

/// <summary>Who holds a lock: the user and their booking, so only that booking can release it.</summary>
public sealed record TicketLockOwner(Guid UserId, Guid BookingId)
{
    public override string ToString() => $"{UserId}:{BookingId}";
}
