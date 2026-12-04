using ticketing_platform.Common;
using ticketing_platform.DTOs;
using ticketing_platform.Services.Security;

namespace ticketing_platform.Services.Payments;

/// <summary>
/// Paying a booking. The checkout creates the charge at the provider (<see cref="IPaymentProvider"/>) and the front end
/// pays it there; the provider's webhook then sells the tickets and confirms the booking. Every change is conditional
/// on the current status, so a webhook delivered twice changes nothing the second time. See <c>Docs/pagamentos.md</c>.
/// </summary>
public interface IPaymentService
{
    /// <summary>
    /// Starts paying a pending booking: creates its payment and the charge at the provider, or returns the ones it
    /// already has (calling twice gives the same client secret). Fails with <see cref="ErrorCode.BookingNotFound"/>,
    /// <see cref="ErrorCode.BookingExpired"/>, <see cref="ErrorCode.InvalidBookingStatus"/>,
    /// <see cref="ErrorCode.InvalidEventStatus"/>, <see cref="ErrorCode.BookingBelowMinimumCharge"/>,
    /// <see cref="ErrorCode.HoldTooShort"/>, <see cref="ErrorCode.Conflict"/> or
    /// <see cref="ErrorCode.PaymentProviderUnavailable"/>.
    /// </summary>
    Task<ServiceResult<CheckoutResponse>> CheckoutAsync(
        Guid bookingId, CurrentUser caller, CancellationToken cancellationToken = default);

    /// <summary>
    /// Handles a webhook from the provider. A paid charge marks the payment succeeded, sells the booking's tickets and
    /// confirms it, in one transaction, then gives the buyer's place in the waiting queue to the next user; when the booking doesn't hold its tickets anymore (or the payment was
    /// cancelled), the charge is refunded and the payment marked refunded. A declined attempt records its error, and a
    /// cancelled charge cancels the payment. Events it doesn't handle, unknown charges and repeated deliveries succeed
    /// without changes, so the provider stops sending them. Fails with
    /// <see cref="ErrorCode.InvalidWebhookSignature"/> or <see cref="ErrorCode.PaymentProviderUnavailable"/> (a
    /// refund failed: the provider sends the event again).
    /// </summary>
    Task<ServiceResult> HandleWebhookAsync(string payload, string signature, CancellationToken cancellationToken = default);
}
