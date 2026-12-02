namespace ticketing_platform.Services.Payments;

/// <summary>
/// What the API asks a payment provider to charge. Amounts are in the currency's unit (reais), not cents: converting
/// is the provider's job.
/// </summary>
/// <param name="PaymentId">Our payment's id. Also the idempotency key: asking again returns the same charge.</param>
/// <param name="BookingId">The booking being paid, kept in the charge's metadata.</param>
/// <param name="Amount">The total to charge.</param>
/// <param name="Currency">ISO 4217, lowercase (<c>brl</c>).</param>
/// <param name="ExpiresAt">UTC. When the booking's hold ends: a Pix code stops working at this time.</param>
public sealed record CreateChargeInput(Guid PaymentId, Guid BookingId, decimal Amount, string Currency, DateTime ExpiresAt);

/// <summary>Where a charge is at the provider.</summary>
public enum ChargeStatus
{
    /// <summary>Waiting for the buyer (or for the bank, in a Pix).</summary>
    Pending,

    /// <summary>Paid.</summary>
    Succeeded,

    /// <summary>Cancelled at the provider; it can't be paid anymore.</summary>
    Cancelled
}

/// <summary>A charge at the provider (a Stripe PaymentIntent).</summary>
/// <param name="ProviderChargeId">The provider's id (<c>pi_...</c>).</param>
/// <param name="ClientSecret">What the front end hands to the provider's SDK to pay. Never stored or logged.</param>
/// <param name="Status">Where the charge is.</param>
/// <param name="Amount">In the currency's unit.</param>
/// <param name="Currency">ISO 4217, lowercase.</param>
public sealed record Charge(string ProviderChargeId, string ClientSecret, ChargeStatus Status, decimal Amount, string Currency);

/// <summary>What the API asks a payment provider to give back.</summary>
/// <param name="PaymentId">Our payment's id; the idempotency key of the refund.</param>
/// <param name="ProviderChargeId">The charge to refund.</param>
/// <param name="Amount">How much, in the currency's unit.</param>
public sealed record RefundInput(Guid PaymentId, string ProviderChargeId, decimal Amount);

/// <summary>Where a refund is at the provider.</summary>
public enum RefundStatus
{
    Pending,
    Succeeded,
    Failed
}

/// <summary>A refund at the provider.</summary>
public sealed record Refund(string ProviderRefundId, RefundStatus Status);

/// <summary>The kinds of webhook event the API understands. Anything else is <see cref="Unknown"/> and ignored.</summary>
public enum PaymentEventType
{
    Unknown,

    /// <summary>The charge was paid.</summary>
    Succeeded,

    /// <summary>An attempt was declined (or a Pix code expired). The charge can still be paid.</summary>
    Failed,

    /// <summary>The charge was cancelled.</summary>
    Cancelled
}

/// <summary>A webhook event already verified and translated from the provider's format.</summary>
/// <param name="Type">What happened.</param>
/// <param name="ProviderChargeId">The charge it's about (<c>pi_...</c>). Empty for <see cref="PaymentEventType.Unknown"/>.</param>
/// <param name="PaymentId">Our payment's id, from the charge's metadata, when present.</param>
/// <param name="Amount">In the currency's unit.</param>
/// <param name="Currency">ISO 4217, lowercase.</param>
/// <param name="Error">The provider's reason, for <see cref="PaymentEventType.Failed"/>.</param>
public sealed record PaymentEvent(
    PaymentEventType Type, string ProviderChargeId, Guid? PaymentId, decimal Amount, string Currency, string? Error);

/// <summary>
/// The provider couldn't be reached or answered with a server error. Nothing is known to have changed there, and the
/// same call (same idempotency key) can be tried again.
/// </summary>
public sealed class PaymentProviderException(string message, Exception innerException)
    : Exception(message, innerException);
