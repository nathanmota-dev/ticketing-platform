using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Moq;
using Stripe;
using ticketing_platform.Services.Payments;

namespace TicketingPlatform.Tests.Services.Payments;

/// <summary>
/// The webhook verification and translation, with a signature built here the way Stripe builds it (HMAC-SHA256 of
/// <c>{timestamp}.{body}</c> with the webhook secret). Calls to the Stripe API go through a mocked
/// <see cref="IStripeClient"/>, so they need no network.
/// </summary>
public class StripePaymentProviderTests
{
    private const string WebhookSecret = "whsec_test_secret";

    private readonly Mock<IStripeClient> _client = new();
    private readonly StripePaymentProvider _provider;

    public StripePaymentProviderTests() => _provider = new StripePaymentProvider(
        _client.Object,
        Options.Create(new StripeSettings
        {
            PublishableKey = "pk_test_123",
            SecretKey = "sk_test_123",
            WebhookSecret = WebhookSecret
        }));

    private static PaymentIntent Intent(string status) =>
        new() { Id = "pi_123", ClientSecret = "pi_123_secret", Status = status, Amount = 55000, Currency = "brl" };

    private void GivenCancelAnswers(Func<Task<PaymentIntent>> answer) =>
        _client
            .Setup(c => c.RequestAsync<PaymentIntent>(
                HttpMethod.Post, "/v1/payment_intents/pi_123/cancel", It.IsAny<BaseOptions>(), It.IsAny<RequestOptions>(),
                It.IsAny<CancellationToken>()))
            .Returns(answer);

    private void GivenIntent(PaymentIntent intent) =>
        _client
            .Setup(c => c.RequestAsync<PaymentIntent>(
                HttpMethod.Get, "/v1/payment_intents/pi_123", It.IsAny<BaseOptions>(), It.IsAny<RequestOptions>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(intent);

    private static StripeException StripeError(HttpStatusCode status, string? code = null) =>
        new(status, new StripeError { Code = code }, "error");

    // ---- CancelChargeAsync ----

    [Fact]
    public async Task CancelCharge_ReturnsTheCancelledCharge()
    {
        GivenCancelAnswers(() => Task.FromResult(Intent("canceled")));

        var charge = await _provider.CancelChargeAsync("pi_123");

        Assert.Equal(ChargeStatus.Cancelled, charge.Status);
        Assert.Equal(550m, charge.Amount);
    }

    [Theory]
    [InlineData("succeeded", ChargeStatus.Succeeded)]
    [InlineData("processing", ChargeStatus.Pending)]
    [InlineData("canceled", ChargeStatus.Cancelled)]
    public async Task CancelCharge_ReadsTheRealStatus_WhenStripeRefusesTheCancel(string status, ChargeStatus expected)
    {
        GivenCancelAnswers(() => throw StripeError(HttpStatusCode.BadRequest, "payment_intent_unexpected_state"));
        GivenIntent(Intent(status));

        var charge = await _provider.CancelChargeAsync("pi_123");

        Assert.Equal(expected, charge.Status);
    }

    [Fact]
    public async Task CancelCharge_ThrowsPaymentProviderException_WhenStripeIsDown()
    {
        GivenCancelAnswers(() => throw StripeError(HttpStatusCode.ServiceUnavailable));

        await Assert.ThrowsAsync<PaymentProviderException>(() => _provider.CancelChargeAsync("pi_123"));
    }

    [Fact]
    public async Task CancelCharge_LetsOtherClientErrorsThrough()
    {
        GivenCancelAnswers(() => throw StripeError(HttpStatusCode.NotFound, "resource_missing"));

        await Assert.ThrowsAsync<StripeException>(() => _provider.CancelChargeAsync("pi_123"));
    }

    // ---- ParseWebhook ----

    private static string Sign(string payload, string secret = WebhookSecret)
    {
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{timestamp}.{payload}"));
        return $"t={timestamp},v1={Convert.ToHexStringLower(hash)}";
    }

    private static string Event(string type, string metadata = """{"paymentId":"0193a1b2-0000-7000-8000-000000000001"}""") =>
        $$"""
          {
            "id": "evt_123",
            "object": "event",
            "api_version": "2026-11-18.endive",
            "created": 1764680000,
            "livemode": false,
            "type": "{{type}}",
            "data": {
              "object": {
                "id": "pi_123",
                "object": "payment_intent",
                "amount": 55000,
                "currency": "brl",
                "status": "succeeded",
                "metadata": {{metadata}},
                "last_payment_error": null
              }
            }
          }
          """;

    [Fact]
    public void PublicKey_IsThePublishableKey() => Assert.Equal("pk_test_123", _provider.PublicKey);

    [Fact]
    public void ParseWebhook_TranslatesAPaidPaymentIntent()
    {
        var payload = Event("payment_intent.succeeded");

        var paymentEvent = _provider.ParseWebhook(payload, Sign(payload));

        Assert.NotNull(paymentEvent);
        Assert.Equal(PaymentEventType.Succeeded, paymentEvent.Type);
        Assert.Equal("pi_123", paymentEvent.ProviderChargeId);
        Assert.Equal(Guid.Parse("0193a1b2-0000-7000-8000-000000000001"), paymentEvent.PaymentId);
        Assert.Equal(550.00m, paymentEvent.Amount);
        Assert.Equal("brl", paymentEvent.Currency);
    }

    [Theory]
    [InlineData("payment_intent.payment_failed", PaymentEventType.Failed)]
    [InlineData("payment_intent.canceled", PaymentEventType.Cancelled)]
    [InlineData("payment_intent.created", PaymentEventType.Unknown)]
    public void ParseWebhook_MapsTheEventType(string type, PaymentEventType expected)
    {
        var payload = Event(type);

        Assert.Equal(expected, _provider.ParseWebhook(payload, Sign(payload))!.Type);
    }

    [Fact]
    public void ParseWebhook_LeavesThePaymentIdNull_WithoutMetadata()
    {
        var payload = Event("payment_intent.succeeded", metadata: "{}");

        Assert.Null(_provider.ParseWebhook(payload, Sign(payload))!.PaymentId);
    }

    [Fact]
    public void ParseWebhook_ReturnsNull_WhenSignedWithAnotherSecret()
    {
        var payload = Event("payment_intent.succeeded");

        Assert.Null(_provider.ParseWebhook(payload, Sign(payload, "whsec_other")));
    }

    [Fact]
    public void ParseWebhook_ReturnsNull_WhenTheBodyWasChanged()
    {
        var payload = Event("payment_intent.succeeded");
        var signature = Sign(payload);

        Assert.Null(_provider.ParseWebhook(payload.Replace("55000", "100"), signature));
    }

    [Fact]
    public void ParseWebhook_ReturnsNull_WithoutSignature() =>
        Assert.Null(_provider.ParseWebhook(Event("payment_intent.succeeded"), string.Empty));
}
