using System.Net;
using Microsoft.Extensions.Options;
using Stripe;

namespace ticketing_platform.Services.Payments;

/// <summary>
/// <see cref="IPaymentProvider"/> on Stripe: a charge is a PaymentIntent that takes card and Pix, in BRL. The only
/// class that knows Stripe.net; nothing of it leaves here. See <c>Docs/pagamentos.md</c>.
/// </summary>
public sealed class StripePaymentProvider(IStripeClient client, IOptions<StripeSettings> options) : IPaymentProvider
{
    private const string BookingIdKey = "bookingId";
    private const string PaymentIdKey = "paymentId";

    /// <summary>Stripe's error when a PaymentIntent's status doesn't allow the call (cancelling a paid one).</summary>
    private const string UnexpectedStateCode = "payment_intent_unexpected_state";

    private readonly StripeSettings _settings = options.Value;
    private readonly PaymentIntentService _paymentIntents = new(client);
    private readonly RefundService _refunds = new(client);

    public string Name => "stripe";

    public string PublicKey => _settings.PublishableKey;

    public Task<Charge> CreateChargeAsync(CreateChargeInput input, CancellationToken cancellationToken = default) =>
        CallAsync(async () =>
        {
            // Every parameter is a function of the input, never of the clock: Stripe refuses an idempotency key sent
            // again with different parameters, so a retry has to send exactly the same request. That's why the Pix
            // code expires at the hold's end (expires_at) and not after the seconds left (expires_after_seconds).
            var intent = await _paymentIntents.CreateAsync(
                new PaymentIntentCreateOptions
                {
                    Amount = ToCents(input.Amount),
                    Currency = input.Currency,
                    AllowedPaymentMethodTypes = ["card", "pix"],
                    PaymentMethodOptions = new PaymentIntentPaymentMethodOptionsOptions
                    {
                        Pix = new PaymentIntentPaymentMethodOptionsPixOptions { ExpiresAt = input.ExpiresAt }
                    },
                    Metadata = new Dictionary<string, string>
                    {
                        [BookingIdKey] = input.BookingId.ToString(),
                        [PaymentIdKey] = input.PaymentId.ToString()
                    }
                },
                new RequestOptions { IdempotencyKey = input.PaymentId.ToString() },
                cancellationToken);

            return ToCharge(intent);
        }, cancellationToken);

    public Task<Charge> GetChargeAsync(string providerChargeId, CancellationToken cancellationToken = default) =>
        CallAsync(async () =>
            ToCharge(await _paymentIntents.GetAsync(providerChargeId, cancellationToken: cancellationToken)),
            cancellationToken);

    public Task<Charge> CancelChargeAsync(string providerChargeId, CancellationToken cancellationToken = default) =>
        CallAsync(async () =>
        {
            try
            {
                return ToCharge(await _paymentIntents.CancelAsync(providerChargeId, cancellationToken: cancellationToken));
            }
            catch (StripeException e) when (e.StripeError?.Code == UnexpectedStateCode)
            {
                // Already succeeded, processing or canceled: Stripe refuses the cancel. Read where it really is.
                return ToCharge(await _paymentIntents.GetAsync(providerChargeId, cancellationToken: cancellationToken));
            }
        }, cancellationToken);

    public Task<Payments.Refund> RefundAsync(RefundInput input, CancellationToken cancellationToken = default) =>
        CallAsync(async () =>
        {
            var refund = await _refunds.CreateAsync(
                new RefundCreateOptions { PaymentIntent = input.ProviderChargeId, Amount = ToCents(input.Amount) },
                new RequestOptions { IdempotencyKey = $"refund-{input.PaymentId}" },
                cancellationToken);

            var status = refund.Status switch
            {
                "succeeded" => RefundStatus.Succeeded,
                "failed" or "canceled" => RefundStatus.Failed,
                _ => RefundStatus.Pending
            };
            return new Payments.Refund(refund.Id, status);
        }, cancellationToken);

    public PaymentEvent? ParseWebhook(string payload, string signature)
    {
        Event stripeEvent;
        try
        {
            // The event's API version is the account's (or the CLI's), which can be newer than the one Stripe.net
            // pins. Only PaymentIntent fields that every version has are read, so a mismatch isn't an error.
            stripeEvent = EventUtility.ConstructEvent(payload, signature, _settings.WebhookSecret,
                throwOnApiVersionMismatch: false);
        }
        catch (StripeException)
        {
            return null;
        }

        var type = stripeEvent.Type switch
        {
            EventTypes.PaymentIntentSucceeded => PaymentEventType.Succeeded,
            EventTypes.PaymentIntentPaymentFailed => PaymentEventType.Failed,
            EventTypes.PaymentIntentCanceled => PaymentEventType.Cancelled,
            _ => PaymentEventType.Unknown
        };

        if (type == PaymentEventType.Unknown || stripeEvent.Data.Object is not PaymentIntent intent)
        {
            return new PaymentEvent(PaymentEventType.Unknown, string.Empty, null, 0, string.Empty, null);
        }

        var paymentId = intent.Metadata.TryGetValue(PaymentIdKey, out var raw) && Guid.TryParse(raw, out var id)
            ? id
            : (Guid?)null;

        return new PaymentEvent(
            type, intent.Id, paymentId, FromCents(intent.Amount), intent.Currency, intent.LastPaymentError?.Message);
    }

    private static Charge ToCharge(PaymentIntent intent)
    {
        var status = intent.Status switch
        {
            "succeeded" => ChargeStatus.Succeeded,
            "canceled" => ChargeStatus.Cancelled,
            _ => ChargeStatus.Pending
        };
        return new Charge(intent.Id, intent.ClientSecret, status, FromCents(intent.Amount), intent.Currency);
    }

    /// <summary>BRL is a two-decimal currency: Stripe takes the amount in centavos.</summary>
    private static long ToCents(decimal amount) => (long)decimal.Round(amount * 100, MidpointRounding.AwayFromZero);

    private static decimal FromCents(long cents) => cents / 100m;

    /// <summary>
    /// Runs a Stripe call, turning the failures worth retrying (no connection, timeout, rate limit, 5xx, and 409: the
    /// same idempotency key still running in another request) into <see cref="PaymentProviderException"/>. A 4xx is a bug in the request and propagates as it is.
    /// </summary>
    private static async Task<T> CallAsync<T>(Func<Task<T>> call, CancellationToken cancellationToken)
    {
        try
        {
            return await call();
        }
        catch (StripeException e) when (IsTransient(e.HttpStatusCode))
        {
            throw new PaymentProviderException($"Stripe answered {(int)e.HttpStatusCode}.", e);
        }
        catch (HttpRequestException e)
        {
            throw new PaymentProviderException("Stripe couldn't be reached.", e);
        }
        catch (TaskCanceledException e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new PaymentProviderException("Stripe timed out.", e);
        }
    }

    private static bool IsTransient(HttpStatusCode status) =>
        status == 0 || status == HttpStatusCode.Conflict || status == HttpStatusCode.TooManyRequests || (int)status >= 500;
}
