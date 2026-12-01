namespace ticketing_platform.Models;

/// <summary>
/// A place where events happen, such as a stadium or a park. Maps the <c>venues</c> table.
/// Anyone can read it; only its creator (an organizer) or an admin can change it.
/// </summary>
public class Venue : BaseEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public required string Name { get; set; }

    public required string Address { get; set; }

    public required string City { get; set; }

    public required string State { get; set; }

    public required string Country { get; set; }

    /// <summary>The user (organizer or admin) who created the venue. Organizers only manage their own venues.</summary>
    public Guid CreatedById { get; set; }

    /// <summary>A venue always has at least one section.</summary>
    public ICollection<VenueSection> Sections { get; set; } = [];
}
