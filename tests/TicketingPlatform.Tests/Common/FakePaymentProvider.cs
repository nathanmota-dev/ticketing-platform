using System.Collections.Concurrent;
using ticketing_platform.Services.Payments;

namespace TicketingPlatform.Tests.Common;

/// <summary>
/// An in-memory <see cref="IPaymentProvider"/> for the integration tests. Idempotent like Stripe: the same payment id
/// gets the same charge. A webhook's payload is the charge id, and only the signature <see cref="ValidSignature"/>
/// passes; the event it yields is "paid in full".
/// </summary>
public sealed class FakePaymentProvider : IPaymentProvider
{
    public const string ValidSignature = "valid";

    private readonly ConcurrentDictionary<string, CreateChargeInput> _charges = new();

    public string Name => "fake";

    public string PublicKey => "pk_test_fake";

    /// <summary>How many times a charge was asked for, counting idempotent repeats.</summary>
    public int CreateCalls;

    public Task<Charge> CreateChargeAsync(CreateChargeInput input, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref CreateCalls);
        var id = ChargeIdOf(input.PaymentId);
        _charges.TryAdd(id, input);
        return Task.FromResult(ToCharge(id, _charges[id]));
    }

    public Task<Charge> GetChargeAsync(string providerChargeId, CancellationToken cancellationToken = default) =>
        Task.FromResult(ToCharge(providerChargeId, _charges[providerChargeId]));

    public Task<Refund> RefundAsync(RefundInput input, CancellationToken cancellationToken = default) =>
        Task.FromResult(new Refund($"re_{input.PaymentId:N}", RefundStatus.Succeeded));

    public PaymentEvent? ParseWebhook(string payload, string signature) =>
        signature == ValidSignature && _charges.TryGetValue(payload, out var input)
            ? new PaymentEvent(PaymentEventType.Succeeded, payload, input.PaymentId, input.Amount, input.Currency, null)
            : null;

    public static string ChargeIdOf(Guid paymentId) => $"pi_{paymentId:N}";

    private static Charge ToCharge(string id, CreateChargeInput input) =>
        new(id, $"{id}_secret", ChargeStatus.Pending, input.Amount, input.Currency);
}
