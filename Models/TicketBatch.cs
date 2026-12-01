namespace ticketing_platform.Models;

/// <summary>
/// A batch ("lote") of tickets of one section of an event, all at the same price. Maps the <c>ticket_batches</c> table.
/// Batches of a section are numbered from 1 and only the lowest-numbered batch with free tickets is on sale:
/// the next one opens when it sells out.
/// </summary>
public class TicketBatch
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid EventId { get; set; }

    public Event Event { get; set; } = null!;

    public Guid SectionId { get; set; }

    /// <summary>1 for the first batch of the section in this event, then 2, 3...</summary>
    public int Number { get; set; }

    public decimal Price { get; set; }

    /// <summary>How many tickets the batch created.</summary>
    public int Quantity { get; set; }

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }
}
