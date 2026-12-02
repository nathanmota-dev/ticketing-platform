namespace ticketing_platform.Services.Payments;

/// <summary>
/// A payment provider (Stripe today). The rest of the API only talks to this interface with the neutral types of
/// <c>PaymentProviderTypes.cs</c>, so another provider is one more implementation registered in <c>Program.cs</c>.
/// Infrastructure failures throw <see cref="PaymentProviderException"/>; everything else is a bug.
/// </summary>
public interface IPaymentProvider
{
    /// <summary>Short lowercase name (<c>stripe</c>), for logs.</summary>
    string Name { get; }

    /// <summary>The public key the front end uses with the provider's SDK.</summary>
    string PublicKey { get; }

    /// <summary>
    /// Creates a charge the buyer pays on the front end. Idempotent by <see cref="CreateChargeInput.PaymentId"/>:
    /// calling again with the same input returns the same charge.
    /// </summary>
    Task<Charge> CreateChargeAsync(CreateChargeInput input, CancellationToken cancellationToken = default);

    /// <summary>Gets a charge by the provider's id.</summary>
    Task<Charge> GetChargeAsync(string providerChargeId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Cancels a charge so it can't be paid anymore, and returns where it ends up. A charge that was already paid,
    /// is being processed or was already cancelled isn't an error: the result says which
    /// (<see cref="ChargeStatus.Succeeded"/>, <see cref="ChargeStatus.Pending"/> or <see cref="ChargeStatus.Cancelled"/>).
    /// </summary>
    Task<Charge> CancelChargeAsync(string providerChargeId, CancellationToken cancellationToken = default);

    /// <summary>Gives a paid charge back. Idempotent by <see cref="RefundInput.PaymentId"/>.</summary>
    Task<Refund> RefundAsync(RefundInput input, CancellationToken cancellationToken = default);

    /// <summary>
    /// Verifies a webhook's signature against its raw body and translates the event. Returns null when the signature
    /// doesn't match (or the body isn't an event), so forged calls are refused.
    /// </summary>
    PaymentEvent? ParseWebhook(string payload, string signature);
}
