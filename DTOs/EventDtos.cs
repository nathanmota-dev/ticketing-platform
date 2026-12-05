using System.ComponentModel.DataAnnotations;
using ticketing_platform.Models;

namespace ticketing_platform.DTOs;

/// <summary>
/// Body of <c>POST /api/events</c>. The event is created as <c>draft</c>.
/// </summary>
public sealed class CreateEventRequest : IValidatableObject
{
    /// <example>Coldplay - Music of the Spheres</example>
    [Required, StringLength(200)]
    public string Name { get; init; } = string.Empty;

    /// <summary>Optional, up to 5000 characters.</summary>
    /// <example>Turnê Music of the Spheres no Brasil.</example>
    [StringLength(5000)]
    public string? Description { get; init; }

    /// <summary>Free text. The client suggests common values (show, sport, theater...) but any is accepted.</summary>
    /// <example>show</example>
    [Required, StringLength(50)]
    public string Category { get; init; } = string.Empty;

    /// <summary>Any existing venue, including ones created by other organizers.</summary>
    /// <example>0197a1b2-0000-7000-8000-000000000000</example>
    [Required]
    public Guid? VenueId { get; init; }

    /// <summary>Must be in the future. Send it with an offset (<c>Z</c> or <c>-03:00</c>).</summary>
    /// <example>2027-03-15T21:00:00-03:00</example>
    [Required]
    public DateTimeOffset? StartsAt { get; init; }

    /// <summary>Optional. When sent, it must be after <c>startsAt</c>.</summary>
    /// <example>2027-03-15T23:30:00-03:00</example>
    public DateTimeOffset? EndsAt { get; init; }

    /// <summary>
    /// Optional. The <c>key</c> of a flyer the caller uploaded with <c>POST /api/uploads</c> (type <c>event_flyer</c>).
    /// </summary>
    /// <example>events/flyers/0197a1b2-0000-7000-8000-000000000000/0197a1b2-0000-7000-8000-000000000001.png</example>
    [StringLength(Event.FlyerKeyMaxLength)]
    public string? FlyerKey { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) =>
        EventRequestRules.Validate(StartsAt, EndsAt);
}

/// <summary>
/// Body of <c>PUT /api/events/{id}</c>. Replaces the event data. The status changes through
/// <c>/publish</c> and <c>/cancel</c>.
/// </summary>
public sealed class UpdateEventRequest : IValidatableObject
{
    /// <example>Coldplay - Music of the Spheres</example>
    [Required, StringLength(200)]
    public string Name { get; init; } = string.Empty;

    /// <summary>Optional, up to 5000 characters.</summary>
    /// <example>Turnê Music of the Spheres no Brasil.</example>
    [StringLength(5000)]
    public string? Description { get; init; }

    /// <summary>Free text. The client suggests common values (show, sport, theater...) but any is accepted.</summary>
    /// <example>show</example>
    [Required, StringLength(50)]
    public string Category { get; init; } = string.Empty;

    /// <summary>Any existing venue, including ones created by other organizers.</summary>
    /// <example>0197a1b2-0000-7000-8000-000000000000</example>
    [Required]
    public Guid? VenueId { get; init; }

    /// <summary>Must be in the future. Send it with an offset (<c>Z</c> or <c>-03:00</c>).</summary>
    /// <example>2027-03-15T21:00:00-03:00</example>
    [Required]
    public DateTimeOffset? StartsAt { get; init; }

    /// <summary>Optional. When sent, it must be after <c>startsAt</c>.</summary>
    /// <example>2027-03-15T23:30:00-03:00</example>
    public DateTimeOffset? EndsAt { get; init; }

    /// <summary>
    /// The event's flyer: its current key to keep it, the <c>key</c> of a new one uploaded with <c>POST /api/uploads</c>
    /// (type <c>event_flyer</c>) to replace it, or null to remove it. The replaced or removed file is deleted.
    /// </summary>
    /// <example>events/flyers/0197a1b2-0000-7000-8000-000000000000/0197a1b2-0000-7000-8000-000000000001.png</example>
    [StringLength(Event.FlyerKeyMaxLength)]
    public string? FlyerKey { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) =>
        EventRequestRules.Validate(StartsAt, EndsAt);
}

/// <summary>
/// Date rules shared by <see cref="CreateEventRequest"/> and <see cref="UpdateEventRequest"/>.
/// </summary>
internal static class EventRequestRules
{

    public static IEnumerable<ValidationResult> Validate(DateTimeOffset? startsAt, DateTimeOffset? endsAt)
    {
        // A missing startsAt is already reported by [Required].
        if (startsAt is null)
        {
            yield break;
        }

        if (startsAt <= DateTimeOffset.UtcNow)
        {
            yield return new ValidationResult("The event must start in the future.", ["StartsAt"]);
        }

        if (endsAt is not null && endsAt <= startsAt)
        {
            yield return new ValidationResult("The event must end after it starts.", ["EndsAt"]);
        }
    }
}

/// <summary>
/// Query string of <c>GET /api/events</c>. Only published events are listed.
/// </summary>
public sealed class EventQuery : IValidatableObject
{
    /// <summary>Filters by name (case-insensitive, partial match).</summary>
    public string? Search { get; init; }

    /// <summary>Filters by the venue's city (case-insensitive, exact match).</summary>
    public string? City { get; init; }

    /// <summary>Filters by category (case-insensitive, exact match).</summary>
    public string? Category { get; init; }

    /// <summary>Events starting at or after this moment. Defaults to now, so past events are hidden.</summary>
    public DateTimeOffset? From { get; init; }

    /// <summary>Events starting before this moment.</summary>
    public DateTimeOffset? To { get; init; }

    /// <summary>Page number, starting at 1.</summary>
    [Range(1, int.MaxValue)]
    public int Page { get; init; } = 1;

    /// <summary>Items per page, from 1 to 100.</summary>
    [Range(1, 100)]
    public int PageSize { get; init; } = 20;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (From is not null && To is not null && To <= From)
        {
            yield return new ValidationResult("'to' must be after 'from'.", [nameof(To)]);
        }
    }
}

/// <summary>
/// Query string of <c>GET /api/events/mine</c>.
/// </summary>
public sealed class MyEventsQuery
{
    /// <summary>Filters by status (<c>draft</c>, <c>published</c> or <c>cancelled</c>). All when empty.</summary>
    public EventStatus? Status { get; init; }

    /// <summary>Page number, starting at 1.</summary>
    [Range(1, int.MaxValue)]
    public int Page { get; init; } = 1;

    /// <summary>Items per page, from 1 to 100.</summary>
    [Range(1, 100)]
    public int PageSize { get; init; } = 20;
}

/// <summary>
/// The venue of an event, without its sections.
/// </summary>
public sealed class EventVenueResponse
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required string City { get; init; }
    public required string State { get; init; }
    public required string Country { get; init; }

    public static EventVenueResponse From(Venue venue) => new()
    {
        Id = venue.Id,
        Name = venue.Name,
        City = venue.City,
        State = venue.State,
        Country = venue.Country
    };
}

/// <summary>
/// An event in a list, without its description.
/// </summary>
public sealed class EventSummaryResponse
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required string Category { get; init; }

    /// <summary>UTC.</summary>
    public required DateTime StartsAt { get; init; }

    /// <summary>UTC.</summary>
    public required DateTime? EndsAt { get; init; }

    public required EventStatus Status { get; init; }
    public required Guid OrganizerId { get; init; }
    public required EventVenueResponse Venue { get; init; }

    /// <summary>Public URL of the flyer, which never expires. Null when the event has none.</summary>
    public required string? FlyerUrl { get; init; }

    /// <summary>Needs <see cref="Event.Venue"/> loaded. <paramref name="flyerUrl"/> is the public URL of <see cref="Event.FlyerKey"/>.</summary>
    public static EventSummaryResponse From(Event ev, string? flyerUrl) => new()
    {
        Id = ev.Id,
        Name = ev.Name,
        Category = ev.Category,
        StartsAt = ev.StartsAt,
        EndsAt = ev.EndsAt,
        Status = ev.Status,
        OrganizerId = ev.OrganizerId,
        Venue = EventVenueResponse.From(ev.Venue),
        FlyerUrl = flyerUrl
    };
}

/// <summary>
/// An event as returned by the API.
/// </summary>
public sealed class EventResponse
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required string? Description { get; init; }
    public required string Category { get; init; }

    /// <summary>UTC.</summary>
    public required DateTime StartsAt { get; init; }

    /// <summary>UTC.</summary>
    public required DateTime? EndsAt { get; init; }

    public required EventStatus Status { get; init; }
    public required Guid OrganizerId { get; init; }
    public required EventVenueResponse Venue { get; init; }

    /// <summary>
    /// Storage key of the flyer: send it back in <c>PUT /api/events/{id}</c> to keep the flyer. Null when the event has none.
    /// </summary>
    public required string? FlyerKey { get; init; }

    /// <summary>Public URL of the flyer, which never expires. Null when the event has none.</summary>
    public required string? FlyerUrl { get; init; }

    public required DateTime CreatedAt { get; init; }
    public required DateTime UpdatedAt { get; init; }

    /// <summary>Needs <see cref="Event.Venue"/> loaded. <paramref name="flyerUrl"/> is the public URL of <see cref="Event.FlyerKey"/>.</summary>
    public static EventResponse From(Event ev, string? flyerUrl) => new()
    {
        Id = ev.Id,
        Name = ev.Name,
        Description = ev.Description,
        Category = ev.Category,
        StartsAt = ev.StartsAt,
        EndsAt = ev.EndsAt,
        Status = ev.Status,
        OrganizerId = ev.OrganizerId,
        Venue = EventVenueResponse.From(ev.Venue),
        FlyerKey = ev.FlyerKey,
        FlyerUrl = flyerUrl,
        CreatedAt = ev.CreatedAt,
        UpdatedAt = ev.UpdatedAt
    };
}
