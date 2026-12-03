using ticketing_platform.Common.Telemetry;
using ticketing_platform.DTOs;
using ticketing_platform.Models;
using ticketing_platform.Repositories;
using ticketing_platform.Services.Locking;
using ticketing_platform.Services.Payments;
using ticketing_platform.Services.SeatChanges;
using ticketing_platform.Services.Security;

namespace ticketing_platform.Services;

/// <summary>How cancelling a booking's pending payment at the provider went.</summary>
public enum PaymentCancelOutcome
{
    /// <summary>Nothing is left to pay: the charge was cancelled, or the booking had no pending payment.</summary>
    Cancelled,

    /// <summary>The charge was already paid (or is being processed): the provider's webhook confirms the booking.</summary>
    InProgress,

    /// <summary>The provider couldn't be reached; the payment is still pending.</summary>
    ProviderUnavailable
}

/// <summary>
/// What the booking and payment services share about a booking's hold: who can see it, the lazy expiration, putting
/// its tickets back on sale (and announcing the freed seats), and cancelling its pending payment at the provider. One place, so the checkout and the
/// webhook follow the same rules as the cancel. It talks to the provider itself, because <c>PaymentService</c> already
/// depends on it.
/// </summary>
public sealed class BookingHolds(
    IBookingRepository bookingRepository,
    IPaymentRepository paymentRepository,
    IPaymentProvider provider,
    ITicketLockService ticketLock,
    ISeatChangePublisher seatChanges,
    TicketingMetrics metrics,
    ILogger<BookingHolds> logger)
{
    /// <summary>The booking when the caller is its user or an admin; null otherwise, so others can't tell it exists.</summary>
    public async Task<Booking?> GetAccessibleAsync(Guid id, CurrentUser caller, CancellationToken cancellationToken)
    {
        var booking = await bookingRepository.GetByIdAsync(id, cancellationToken);
        return booking is not null && caller.CanManage(booking.UserId) ? booking : null;
    }

    /// <summary>
    /// Marks a pending booking whose hold ran out as expired and frees its tickets, after cancelling its pending
    /// payment at the provider (best effort). Returns whether it expired: a booking whose charge was already paid isn't
    /// expired, so the webhook can still sell it (or refund it, if someone took the tickets).
    /// </summary>
    public async Task<bool> ExpireIfDueAsync(Booking booking, DateTime now, CancellationToken cancellationToken)
    {
        if (!booking.IsDue(now))
        {
            return false;
        }

        // Before the tickets go back on sale, so nobody pays for a booking that's gone. When the provider is down, the
        // booking expires anyway: if that charge gets paid, the webhook refunds it.
        if (await CancelPaymentAsync(booking, now, cancellationToken) == PaymentCancelOutcome.InProgress)
        {
            logger.LogInformation("Booking {BookingId} is due but its payment is already paid; left to the webhook",
                booking.Id);
            return false;
        }

        await ReleaseAsync(booking, BookingStatus.Expired, now, cancellationToken);
        metrics.BookingExpired();
        logger.LogInformation("Booking {BookingId} expired", booking.Id);
        return true;
    }

    /// <summary>
    /// Cancels the booking's pending payment: first the charge at the provider, then the payment row (pending to
    /// cancelled). Runs outside any transaction (it's an HTTP call). A payment whose charge was never recorded (the
    /// checkout failed half way) is only cancelled here; if that charge gets paid, the webhook refunds it.
    /// </summary>
    public async Task<PaymentCancelOutcome> CancelPaymentAsync(
        Booking booking, DateTime now, CancellationToken cancellationToken)
    {
        var payment = await paymentRepository.GetActiveForBookingAsync(booking.Id, cancellationToken);
        if (payment is null || payment.Status != PaymentStatus.Pending)
        {
            return payment?.Status == PaymentStatus.Succeeded
                ? PaymentCancelOutcome.InProgress
                : PaymentCancelOutcome.Cancelled;
        }

        if (payment.ProviderPaymentId is not null)
        {
            Charge charge;
            try
            {
                charge = await provider.CancelChargeAsync(payment.ProviderPaymentId, cancellationToken);
            }
            catch (PaymentProviderException e)
            {
                logger.LogWarning(e, "Payment provider {Provider} failed to cancel payment {PaymentId} of booking {BookingId}",
                    provider.Name, payment.Id, booking.Id);
                return PaymentCancelOutcome.ProviderUnavailable;
            }

            if (charge.Status != ChargeStatus.Cancelled)
            {
                logger.LogInformation(
                    "Payment {PaymentId} of booking {BookingId} can't be cancelled: the charge is {ChargeStatus}",
                    payment.Id, booking.Id, charge.Status);
                return PaymentCancelOutcome.InProgress;
            }
        }

        if (await paymentRepository.MarkCancelledAsync(payment.Id, now, cancellationToken))
        {
            metrics.PaymentCancelled();
            logger.LogInformation("Payment {PaymentId} of booking {BookingId} cancelled", payment.Id, booking.Id);
        }

        return PaymentCancelOutcome.Cancelled;
    }

    /// <summary>
    /// Puts the tickets the booking still holds back on sale and moves it to <paramref name="status"/>. After the
    /// commit, announces the freed seats to the clients watching the event.
    /// </summary>
    public async Task ReleaseAsync(Booking booking, BookingStatus status, DateTime now, CancellationToken cancellationToken)
    {
        await using var transaction = await bookingRepository.BeginTransactionAsync(cancellationToken);

        var released = await bookingRepository.ReleaseTicketsAsync(booking.Id, cancellationToken);
        booking.Status = status;
        await bookingRepository.SaveChangesAsync(cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        await UnlockAsync(booking);

        var change = SeatChange.ForSeats(
            booking.EventId, now, released.Select(t => (t.TicketId, t.SectionId, t.SeatId)), SeatAvailability.Available);
        if (change is not null)
        {
            seatChanges.Publish(change);
        }
    }

    /// <summary>Releases the booking's ticket lock in Redis. Best effort: the TTL removes whatever this misses.</summary>
    public Task UnlockAsync(Booking booking) =>
        ticketLock.ReleaseAsync(
            booking.Items.Select(i => i.TicketId).ToList(), new TicketLockOwner(booking.UserId, booking.Id));
}
