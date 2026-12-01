namespace ticketing_platform.Models;

/// <summary>
/// A numbered seat of a <see cref="VenueSectionType.Seated"/> section. Maps the <c>seats</c> table.
/// Seats are generated from the rows of the request (row "A" with 40 seats becomes A-1 to A-40).
/// </summary>
public class Seat
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid SectionId { get; set; }

    public VenueSection Section { get; set; } = null!;

    /// <summary>Row label, such as <c>A</c> or <c>AA</c>.</summary>
    public required string RowLabel { get; set; }

    /// <summary>Order of the row in the section, starting at 0. Keeps rows like "Z" and "AA" in the intended order.</summary>
    public int RowPosition { get; set; }

    /// <summary>Seat number in the row, starting at 1.</summary>
    public int Number { get; set; }
}
