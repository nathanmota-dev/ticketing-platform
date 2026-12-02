using ticketing_platform.Models;

namespace ticketing_platform.Repositories;

/// <summary>
/// Data access for <see cref="Payment"/>. Every write runs right away and the updates are conditional on the current
/// state, so concurrent checkouts and repeated webhooks never trip over each other. Transactions come from <see cref="IBookingRepository.BeginTransactionAsync"/> (same DbContext).
/// </summary>
public interface IPaymentRepository
{
    /// <summary>Gets a payment (tracked), or null.</summary>
    Task<Payment?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Gets the payment of the provider's charge (<c>pi_...</c>, tracked), or null.</summary>
    Task<Payment?> GetByProviderIdAsync(string providerPaymentId, CancellationToken cancellationToken = default);

    /// <summary>Gets the booking's live payment (pending or succeeded, tracked), or null. There's at most one.</summary>
    Task<Payment?> GetActiveForBookingAsync(Guid bookingId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Inserts the payment right away. Returns false, inserting nothing, when the booking already has a live payment
    /// (another checkout got there first: the partial unique index <c>ix_payments_booking_id_active</c>).
    /// </summary>
    Task<bool> TryInsertAsync(Payment payment, CancellationToken cancellationToken = default);

    /// <summary>
    /// Moves the payment from pending to succeeded, only if it's still pending. Runs right away. Returns whether it
    /// did: false means another delivery of the same webhook already did it (or the payment left pending).
    /// </summary>
    Task<bool> MarkSucceededAsync(Guid paymentId, DateTime now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Moves the payment from pending to cancelled, only if it's still pending. Runs right away. Returns whether it did.
    /// </summary>
    Task<bool> MarkCancelledAsync(Guid paymentId, DateTime now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Moves a payment that was paid too late (still pending, or cancelled here while the charge was paid) to
    /// refunded. Runs right away. Returns whether it did: false means another delivery already did it.
    /// </summary>
    Task<bool> MarkRefundedAsync(Guid paymentId, DateTime now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records why the last attempt was declined, only if the payment is still pending (the buyer can try again).
    /// Runs right away.
    /// </summary>
    Task SetLastErrorAsync(Guid paymentId, string? error, DateTime now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records the provider's id on the payment, if it has none yet. Runs right away. Two checkouts of the same payment
    /// get the same charge (same idempotency key), so whichever writes first, the value is the same.
    /// </summary>
    Task SetProviderIdAsync(Guid paymentId, string providerPaymentId, DateTime now, CancellationToken cancellationToken = default);
}
