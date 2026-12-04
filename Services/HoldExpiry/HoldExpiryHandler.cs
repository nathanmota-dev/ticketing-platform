using Microsoft.EntityFrameworkCore;
using ticketing_platform.Common.Telemetry;
using ticketing_platform.Data.Security;
using ticketing_platform.Models;
using ticketing_platform.Repositories;

namespace ticketing_platform.Services.HoldExpiry;

/// <summary>What the hold expiry consumer found for a booking.</summary>
public enum HoldExpiryOutcome
{
    /// <summary>The booking was pending and due: it expired, and its seats were announced as free.</summary>
    Expired,

    /// <summary>No booking with this id.</summary>
    NotFound,

    /// <summary>The booking was no longer pending (paid, cancelled, or already expired by the lazy expiration).</summary>
    Settled,

    /// <summary>The hold hasn't run out yet (clock skew beyond the margin); left to the lazy expiration.</summary>
    NotDue,

    /// <summary>Its payment was already paid: left to the webhook, which confirms it.</summary>
    PaymentInProgress
}

/// <summary>Handles one hold expiry message. Scoped: the consumer opens a scope per message.</summary>
public interface IHoldExpiryHandler
{
    Task<HoldExpiryOutcome> HandleAsync(Guid bookingId, CancellationToken cancellationToken);
}

/// <summary>
/// Expires a booking whose hold ran out, with the same rules as the lazy expiration
/// (<see cref="BookingHolds.ExpireIfDueAsync"/>: cancel the pending payment, free the tickets, announce the seats).
/// Every message is handled as if it could come twice: whatever isn't a pending, due booking is left alone.
/// </summary>
public sealed class HoldExpiryHandler(
    DbAccessContext dbAccess,
    IBookingRepository bookingRepository,
    BookingHolds holds,
    TimeProvider timeProvider,
    TicketingMetrics metrics,
    ILogger<HoldExpiryHandler> logger) : IHoldExpiryHandler
{
    public async Task<HoldExpiryOutcome> HandleAsync(Guid bookingId, CancellationToken cancellationToken)
    {
        // The consumer acts for nobody, on any user's booking. Only the API publishes to these queues (it takes the
        // broker's credentials), like only the provider signs the webhook.
        dbAccess.AsSystem();

        var outcome = await ExpireAsync(bookingId, cancellationToken);
        metrics.HoldExpiryProcessed(ToTag(outcome));
        return outcome;
    }

    private async Task<HoldExpiryOutcome> ExpireAsync(Guid bookingId, CancellationToken cancellationToken)
    {
        var booking = await bookingRepository.GetByIdAsync(bookingId, cancellationToken);
        if (booking is null)
        {
            logger.LogWarning("Hold expiry of booking {BookingId}, which doesn't exist", bookingId);
            return HoldExpiryOutcome.NotFound;
        }

        if (booking.Status != BookingStatus.Pending)
        {
            return HoldExpiryOutcome.Settled;
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (!booking.IsDue(now))
        {
            logger.LogWarning(
                "Hold expiry of booking {BookingId} arrived before its hold ends at {ExpiresAt}; left to the lazy expiration",
                booking.Id, booking.ExpiresAt);
            return HoldExpiryOutcome.NotDue;
        }

        try
        {
            if (!await holds.ExpireIfDueAsync(booking, now, cancellationToken))
            {
                return HoldExpiryOutcome.PaymentInProgress;
            }
        }
        catch (DbUpdateConcurrencyException)
        {
            // The lazy expiration, a cancel or the webhook changed the booking first (its xmin moved): it's theirs.
            logger.LogInformation("Booking {BookingId} changed while its hold expired; left as it is", booking.Id);
            return HoldExpiryOutcome.Settled;
        }

        metrics.HoldExpiryLag(now - booking.ExpiresAt);
        return HoldExpiryOutcome.Expired;
    }

    /// <summary>The outcome as a metric tag.</summary>
    public static string ToTag(HoldExpiryOutcome outcome) => outcome switch
    {
        HoldExpiryOutcome.Expired => "expired",
        HoldExpiryOutcome.NotFound => "not_found",
        HoldExpiryOutcome.Settled => "settled",
        HoldExpiryOutcome.NotDue => "not_due",
        HoldExpiryOutcome.PaymentInProgress => "payment_in_progress",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null)
    };
}
