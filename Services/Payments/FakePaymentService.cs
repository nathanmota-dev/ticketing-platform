namespace ticketing_platform.Services.Payments;

/// <summary>
/// Approves every charge with a made-up reference. Stands in for Stripe while the purchase flow is built.
/// </summary>
public sealed class FakePaymentService : IPaymentService
{
    public Task<PaymentResult> ChargeAsync(
        Guid bookingId, decimal amount, PaymentDetails details, CancellationToken cancellationToken = default) =>
        Task.FromResult(PaymentResult.Approve($"fake_{Guid.CreateVersion7():N}"));
}
