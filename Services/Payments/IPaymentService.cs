namespace ticketing_platform.Services.Payments;

/// <summary>Card data sent to the payment provider. Never stored or logged.</summary>
public sealed record PaymentDetails(string CardNumber, string HolderName);

/// <summary>Outcome of a charge: approved with the provider's reference, or declined.</summary>
public sealed record PaymentResult(bool Approved, string? Reference)
{
    public static PaymentResult Approve(string reference) => new(true, reference);

    public static PaymentResult Decline() => new(false, null);
}

/// <summary>
/// Charges a booking. Fake for now (<see cref="FakePaymentService"/>); Stripe later.
/// </summary>
public interface IPaymentService
{
    /// <summary>Charges <paramref name="amount"/> for the booking. Declines are results, not exceptions.</summary>
    Task<PaymentResult> ChargeAsync(
        Guid bookingId, decimal amount, PaymentDetails details, CancellationToken cancellationToken = default);
}
