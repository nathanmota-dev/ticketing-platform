namespace ticketing_platform.Models;

/// <summary>
/// A purchase (or an attempt) of tickets of one event by a user. Maps the <c>bookings</c> table.
/// The reserve creates it <see cref="BookingStatus.Pending"/> and holds its tickets until <see cref="ExpiresAt"/>;
/// the confirm pays and sells them. The items stay as history after the booking expires or is cancelled.
/// </summary>
public class Booking
{
    /// <summary>How long a reserve holds the tickets.</summary>
    public static readonly TimeSpan HoldDuration = TimeSpan.FromMinutes(10);

    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid UserId { get; set; }

    public Guid EventId { get; set; }

    public Event Event { get; set; } = null!;

    public BookingStatus Status { get; set; } = BookingStatus.Pending;

    /// <summary>Sum of the item prices.</summary>
    public decimal TotalAmount { get; set; }

    /// <summary>UTC. The reserve time plus <see cref="HoldDuration"/>.</summary>
    public DateTime ExpiresAt { get; set; }

    /// <summary>UTC. Set by the confirm.</summary>
    public DateTime? ConfirmedAt { get; set; }

    /// <summary>Id of the payment (fake for now, Stripe later).</summary>
    public string? PaymentReference { get; set; }

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>PostgreSQL <c>xmin</c>: a confirm and a cancel of the same booking at the same time can't both win.</summary>
    public uint Version { get; set; }

    public List<BookingItem> Items { get; set; } = [];

    /// <summary>Whether the booking is pending and its hold has run out at <paramref name="now"/>.</summary>
    public bool IsDue(DateTime now) => Status == BookingStatus.Pending && ExpiresAt <= now;
}
