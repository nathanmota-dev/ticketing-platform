using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ticketing_platform.DTOs;
using ticketing_platform.Services.Payments;

namespace ticketing_platform.Controllers;

/// <summary>
/// Calls from the payment provider. The checkout itself is <c>POST /api/bookings/{id}/checkout</c>.
/// </summary>
[Route("api/payments")]
[Tags("Payments")]
public sealed class PaymentsController(IPaymentService paymentService) : ApiControllerBase
{
    /// <summary>
    /// Stripe's webhook. Anonymous (Stripe has no session): the <c>Stripe-Signature</c> header, an HMAC of the raw
    /// body with the webhook secret, proves the call came from Stripe. A paid PaymentIntent sells the booking's
    /// tickets and confirms it, or is refunded when the booking lost its tickets in the meantime. A declined attempt
    /// records the error (the buyer can try again) and a cancelled PaymentIntent cancels the payment. Repeated
    /// deliveries and events the API doesn't handle answer 200 and change nothing.
    /// </summary>
    /// <param name="cancellationToken"></param>
    /// <response code="200">Event received.</response>
    /// <response code="400">The signature doesn't match the body (<c>InvalidWebhookSignature</c>).</response>
    /// <response code="502">A refund failed at Stripe; Stripe sends the event again (<c>PaymentProviderUnavailable</c>).</response>
    [HttpPost("stripe/webhook")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult> StripeWebhook(CancellationToken cancellationToken)
    {
        // The signature covers the exact bytes Stripe sent, so the body is read raw, never model-bound.
        using var reader = new StreamReader(Request.Body);
        var payload = await reader.ReadToEndAsync(cancellationToken);
        var signature = Request.Headers["Stripe-Signature"].ToString();

        var result = await paymentService.HandleWebhookAsync(payload, signature, cancellationToken);
        return FromResult(result, () => Ok());
    }
}
