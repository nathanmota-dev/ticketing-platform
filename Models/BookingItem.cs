namespace ticketing_platform.Models;

/// <summary>
/// A ticket that went into a booking, and its price at the time of the reserve. Maps the <c>booking_items</c> table.
/// Unlike <see cref="Ticket.BookingId"/> (who holds the ticket now), it's kept after the booking expires or is cancelled.
/// </summary>
public class BookingItem
{
    public Guid BookingId { get; set; }

    public Booking Booking { get; set; } = null!;

    public Guid TicketId { get; set; }

    public decimal Price { get; set; }
}
