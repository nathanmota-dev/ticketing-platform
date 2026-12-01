namespace ticketing_platform.Models;

/// <summary>
/// A ticket on sale for an event. Maps the <c>tickets</c> table. Tickets are generated in batches
/// (<see cref="TicketBatch"/>): one per seat in a seated section, or <c>quantity</c> tickets without a seat
/// in a general admission section.
/// </summary>
public class Ticket
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid EventId { get; set; }

    public Event Event { get; set; } = null!;

    public Guid SectionId { get; set; }

    /// <summary>Null in a general admission section.</summary>
    public Guid? SeatId { get; set; }

    public Guid BatchId { get; set; }

    /// <summary>Copied from the batch when the ticket is generated.</summary>
    public decimal Price { get; set; }

    public TicketStatus Status { get; set; } = TicketStatus.Available;

    /// <summary>PostgreSQL <c>xmin</c>, used as concurrency token by EF updates.</summary>
    public uint Version { get; set; }
}
