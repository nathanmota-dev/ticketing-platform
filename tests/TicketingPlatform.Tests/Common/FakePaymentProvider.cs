using System.Collections.Concurrent;
using ticketing_platform.Services.Payments;

namespace TicketingPlatform.Tests.Common;

/// <summary>
/// An in-memory <see cref="IPaymentProvider"/> for the integration tests. Idempotent like Stripe: the same payment id
/// gets the same charge, and the same payment id gets one refund. Charges move like a PaymentIntent: a paid charge
/// can't be cancelled and a cancelled one can't be paid. A webhook's payload is the charge id ("paid in full"), or
/// <c>failed:</c> / <c>canceled:</c> plus the charge id; only the signature <see cref="ValidSignature"/> passes.
/// </summary>
public sealed class FakePaymentProvider : IPaymentProvider
{
    public const string ValidSignature = "valid";
    public const string FailedPrefix = "failed:";
    public const string CanceledPrefix = "canceled:";

    private readonly ConcurrentDictionary<string, CreateChargeInput> _charges = new();
    private readonly ConcurrentDictionary<string, ChargeStatus> _statuses = new();
    private readonly ConcurrentDictionary<Guid, Refund> _refunds = new();
    private readonly Lock _gate = new();

    public string Name => "fake";

    public string PublicKey => "pk_test_fake";

    /// <summary>How many times a charge was asked for, counting idempotent repeats.</summary>
    public int CreateCalls;

    /// <summary>The payments refunded (once each, like the idempotency key).</summary>
    public IReadOnlyCollection<Guid> RefundedPayments => _refunds.Keys.ToList();

    public Task<Charge> CreateChargeAsync(CreateChargeInput input, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref CreateCalls);
        var id = ChargeIdOf(input.PaymentId);
        _charges.TryAdd(id, input);
        _statuses.TryAdd(id, ChargeStatus.Pending);
        return Task.FromResult(ToCharge(id));
    }

    public Task<Charge> GetChargeAsync(string providerChargeId, CancellationToken cancellationToken = default) =>
        Task.FromResult(ToCharge(providerChargeId));

    public Task<Charge> CancelChargeAsync(string providerChargeId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_statuses[providerChargeId] == ChargeStatus.Pending)
            {
                _statuses[providerChargeId] = ChargeStatus.Cancelled;
            }
        }

        return Task.FromResult(ToCharge(providerChargeId));
    }

    public Task<Refund> RefundAsync(RefundInput input, CancellationToken cancellationToken = default) =>
        Task.FromResult(_refunds.GetOrAdd(input.PaymentId, id => new Refund($"re_{id:N}", RefundStatus.Succeeded)));

    /// <summary>
    /// The buyer pays the charge at the provider (before any webhook). Returns false when it can't be paid anymore
    /// (cancelled).
    /// </summary>
    public bool Pay(Guid paymentId)
    {
        var id = ChargeIdOf(paymentId);
        lock (_gate)
        {
            if (_statuses[id] == ChargeStatus.Cancelled)
            {
                return false;
            }

            _statuses[id] = ChargeStatus.Succeeded;
            return true;
        }
    }

    public ChargeStatus StatusOf(Guid paymentId) => _statuses[ChargeIdOf(paymentId)];

    public PaymentEvent? ParseWebhook(string payload, string signature)
    {
        if (signature != ValidSignature)
        {
            return null;
        }

        var (type, id, error) = payload switch
        {
            _ when payload.StartsWith(FailedPrefix) => (PaymentEventType.Failed, payload[FailedPrefix.Length..], "Your card was declined."),
            _ when payload.StartsWith(CanceledPrefix) => (PaymentEventType.Cancelled, payload[CanceledPrefix.Length..], null),
            _ => (PaymentEventType.Succeeded, payload, (string?)null)
        };

        return _charges.TryGetValue(id, out var input)
            ? new PaymentEvent(type, id, input.PaymentId, input.Amount, input.Currency, error)
            : null;
    }

    public static string ChargeIdOf(Guid paymentId) => $"pi_{paymentId:N}";

    private Charge ToCharge(string id)
    {
        var input = _charges[id];
        return new Charge(id, $"{id}_secret", _statuses[id], input.Amount, input.Currency);
    }
}
