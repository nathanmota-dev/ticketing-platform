using ticketing_platform.Common.Telemetry;
using ticketing_platform.Models;
using ticketing_platform.Repositories;
using ticketing_platform.Services.Locking;
using ticketing_platform.Services.Security;

namespace ticketing_platform.Services;

/// <summary>
/// What the booking and payment services share about a booking's hold: who can see it, the lazy expiration, and
/// putting its tickets back on sale. One place, so the checkout and the webhook follow the same rules as the cancel.
/// </summary>
public sealed class BookingHolds(
    IBookingRepository bookingRepository,
    ITicketLockService ticketLock,
    TicketingMetrics metrics,
    ILogger<BookingHolds> logger)
{
    /// <summary>The booking when the caller is its user or an admin; null otherwise, so others can't tell it exists.</summary>
    public async Task<Booking?> GetAccessibleAsync(Guid id, CurrentUser caller, CancellationToken cancellationToken)
    {
        var booking = await bookingRepository.GetByIdAsync(id, cancellationToken);
        return booking is not null && caller.CanManage(booking.UserId) ? booking : null;
    }

    /// <summary>Marks a pending booking whose hold ran out as expired and frees its tickets. Returns whether it did.</summary>
    public async Task<bool> ExpireIfDueAsync(Booking booking, DateTime now, CancellationToken cancellationToken)
    {
        if (!booking.IsDue(now))
        {
            return false;
        }

        await ReleaseAsync(booking, BookingStatus.Expired, cancellationToken);
        metrics.BookingExpired();
        logger.LogInformation("Booking {BookingId} expired", booking.Id);
        return true;
    }

    /// <summary>Puts the tickets the booking still holds back on sale and moves it to <paramref name="status"/>.</summary>
    public async Task ReleaseAsync(Booking booking, BookingStatus status, CancellationToken cancellationToken)
    {
        await using var transaction = await bookingRepository.BeginTransactionAsync(cancellationToken);

        await bookingRepository.ReleaseTicketsAsync(booking.Id, cancellationToken);
        booking.Status = status;
        await bookingRepository.SaveChangesAsync(cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        await UnlockAsync(booking);
    }

    /// <summary>Releases the booking's ticket lock in Redis. Best effort: the TTL removes whatever this misses.</summary>
    public Task UnlockAsync(Booking booking) =>
        ticketLock.ReleaseAsync(
            booking.Items.Select(i => i.TicketId).ToList(), new TicketLockOwner(booking.UserId, booking.Id));
}
