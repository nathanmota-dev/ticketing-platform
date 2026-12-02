namespace ticketing_platform.DTOs;

/// <summary>
/// Answer of <c>POST /api/bookings/{id}/checkout</c>: what the front end needs to pay with the provider's SDK
/// (Stripe.js Payment Element, card or Pix). The booking is confirmed by the provider's webhook, not by this answer.
/// </summary>
public sealed class CheckoutResponse
{
    /// <summary>Our payment's id.</summary>
    public required Guid PaymentId { get; init; }

    /// <summary>Hand it to the provider's SDK to pay. Never stored by the API.</summary>
    /// <example>pi_3Q..._secret_...</example>
    public required string ClientSecret { get; init; }

    /// <summary>The provider's public key, for the SDK.</summary>
    /// <example>pk_test_...</example>
    public required string PublishableKey { get; init; }

    /// <summary>The booking's total.</summary>
    /// <example>550.00</example>
    public required decimal Amount { get; init; }

    /// <summary>ISO 4217, lowercase.</summary>
    /// <example>brl</example>
    public required string Currency { get; init; }

    /// <summary>UTC. The booking's hold ends here; a Pix code stops working at this time too.</summary>
    public required DateTime ExpiresAt { get; init; }
}
