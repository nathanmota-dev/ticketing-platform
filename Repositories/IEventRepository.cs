using ticketing_platform.Models;

namespace ticketing_platform.Repositories;

/// <summary>
/// Data access for <see cref="Event"/>. Deleted events, and events of deleted venues, are never returned.
/// Writes are only persisted after <see cref="SaveChangesAsync"/>.
/// </summary>
public interface IEventRepository
{
    /// <summary>Gets an event with its venue, in any status, or null if it doesn't exist.</summary>
    Task<Event?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Gets one page of published events with their venue, ordered by start date.</summary>
    /// <param name="search">Partial, case-insensitive match on the name. Null or empty returns all.</param>
    /// <param name="city">Case-insensitive, exact match on the venue's city. Null or empty returns all.</param>
    /// <param name="category">Case-insensitive, exact match on the category. Null or empty returns all.</param>
    /// <param name="from">Events starting at or after this moment (UTC).</param>
    /// <param name="to">Events starting before this moment (UTC). Null for no limit.</param>
    /// <param name="skip">Rows to skip.</param>
    /// <param name="take">Rows to return.</param>
    /// <param name="cancellationToken"></param>
    Task<(IReadOnlyList<Event> Items, int Total)> ListPublishedAsync(
        string? search, string? city, string? category, DateTime from, DateTime? to, int skip, int take,
        CancellationToken cancellationToken = default);

    /// <summary>Gets one page of the organizer's events with their venue, in any status, newest start date first.</summary>
    /// <param name="organizerId">The organizer.</param>
    /// <param name="status">Only events in this status. Null returns all.</param>
    /// <param name="skip">Rows to skip.</param>
    /// <param name="take">Rows to return.</param>
    /// <param name="cancellationToken"></param>
    Task<(IReadOnlyList<Event> Items, int Total)> ListByOrganizerAsync(
        Guid organizerId, EventStatus? status, int skip, int take, CancellationToken cancellationToken = default);

    /// <summary>Whether the venue has events that aren't cancelled and start after <paramref name="now"/>.</summary>
    Task<bool> HasUpcomingEventsAsync(Guid venueId, DateTime now, CancellationToken cancellationToken = default);

    void Add(Event ev);

    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}
