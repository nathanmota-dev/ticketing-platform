namespace ticketing_platform.Models;

/// <summary>
/// A sector of a venue, such as "Pista" or "Cadeira Inferior A". Maps the <c>venue_sections</c> table.
/// Tickets will point to a section, and the price will be set per section.
/// </summary>
public class VenueSection
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid VenueId { get; set; }

    public Venue Venue { get; set; } = null!;

    /// <summary>Unique within the venue, ignoring case.</summary>
    public required string Name { get; set; }

    public VenueSectionType Type { get; set; }

    /// <summary>
    /// How many tickets fit. For <see cref="VenueSectionType.GeneralAdmission"/> it comes from the request;
    /// for <see cref="VenueSectionType.Seated"/> it's the number of seats.
    /// </summary>
    public int Capacity { get; set; }

    /// <summary>Empty for <see cref="VenueSectionType.GeneralAdmission"/>.</summary>
    public ICollection<Seat> Seats { get; set; } = [];
}
