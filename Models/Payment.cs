namespace ticketing_platform.Models;

/// <summary>
/// A payment of a booking at the payment provider (a Stripe PaymentIntent). Maps the <c>payments</c> table. A booking
/// can have several over time (history), but at most one <see cref="PaymentStatus.Pending"/> or
/// <see cref="PaymentStatus.Succeeded"/>. See <c>Docs/pagamentos.md</c>.
/// </summary>
public class Payment
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid BookingId { get; set; }

    public Booking Booking { get; set; } = null!;

    /// <summary>
    /// The provider's id (<c>pi_...</c>). Null between the insert and the provider's answer; the payment's id is the
    /// idempotency key, so a retry gets the same PaymentIntent.
    /// </summary>
    public string? ProviderPaymentId { get; set; }

    /// <summary>The booking's total at checkout.</summary>
    public decimal Amount { get; set; }

    /// <summary>ISO 4217, lowercase (<c>brl</c>).</summary>
    public string Currency { get; set; } = string.Empty;

    public PaymentStatus Status { get; set; } = PaymentStatus.Pending;

    /// <summary>Why the last attempt was declined, as the provider said.</summary>
    public string? LastError { get; set; }

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>UTC.</summary>
    public DateTime UpdatedAt { get; set; }

    /// <summary>PostgreSQL <c>xmin</c>: two webhook deliveries of the same payment can't both change it.</summary>
    public uint Version { get; set; }
}
