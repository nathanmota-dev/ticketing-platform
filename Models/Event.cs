namespace ticketing_platform.Models;

/// <summary>
/// Something people buy tickets for, such as a show or a match. Maps the <c>events</c> table.
/// It happens at a <see cref="Models.Venue"/> and belongs to the organizer who created it:
/// only that organizer or an admin can change it.
/// </summary>
public class Event : BaseEntity
{
    /// <summary>Longest <see cref="FlyerKey"/>, in the column and in the requests.</summary>
    public const int FlyerKeyMaxLength = 300;

    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>The user (organizer or admin) who created the event.</summary>
    public Guid OrganizerId { get; set; }

    public Guid VenueId { get; set; }

    public Venue Venue { get; set; } = null!;

    public required string Name { get; set; }

    public string? Description { get; set; }

    /// <summary>Free text (e.g. "show", "sport"). The client suggests common values but can send any.</summary>
    public required string Category { get; set; }

    /// <summary>UTC.</summary>
    public DateTime StartsAt { get; set; }

    /// <summary>UTC. Optional; when set, it's after <see cref="StartsAt"/>.</summary>
    public DateTime? EndsAt { get; set; }

    public EventStatus Status { get; set; } = EventStatus.Draft;

    /// <summary>
    /// Storage key of the event's flyer (cover image), uploaded with <c>POST /api/uploads</c>. Null when it has none.
    /// The public URL is built from it, so it never expires.
    /// </summary>
    public string? FlyerKey { get; set; }
}
