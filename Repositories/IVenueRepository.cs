using ticketing_platform.Models;

namespace ticketing_platform.Repositories;

/// <summary>
/// How many seats a row of a seated section has. Lets a venue be shown without loading every seat.
/// </summary>
public sealed record SeatRowSummary(Guid SectionId, int RowPosition, string RowLabel, int SeatCount);

/// <summary>
/// Data access for <see cref="Venue"/>, its sections and seats. Deleted venues (and their sections and seats)
/// are never returned. Writes are only persisted after <see cref="SaveChangesAsync"/>.
/// </summary>
public interface IVenueRepository
{
    /// <summary>Gets a venue with its sections (without seats), or null if it doesn't exist.</summary>
    Task<Venue?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Gets one page of venues with their sections (without seats), ordered by name.</summary>
    /// <param name="search">Partial, case-insensitive match on the name. Null or empty returns all.</param>
    /// <param name="city">Case-insensitive, exact match on the city. Null or empty returns all.</param>
    Task<(IReadOnlyList<Venue> Items, int Total)> ListAsync(
        string? search, string? city, int skip, int take, CancellationToken cancellationToken = default);

    /// <summary>Counts the seats of each row of the venue's seated sections, ordered by section and row position.</summary>
    Task<IReadOnlyList<SeatRowSummary>> GetRowSummariesAsync(Guid venueId, CancellationToken cancellationToken = default);

    void Add(Venue venue);

    /// <summary>Adds a section (and its seats) to a venue that is already tracked.</summary>
    void AddSection(VenueSection section);

    /// <summary>Deletes the section. Its seats go with it (database cascade).</summary>
    void RemoveSection(VenueSection section);

    /// <summary>Deletes every seat of the section, so new ones can be added in the same save.</summary>
    Task RemoveSeatsAsync(Guid sectionId, CancellationToken cancellationToken = default);

    void AddSeats(IEnumerable<Seat> seats);

    /// <summary>Marks the venue as changed so its <c>UpdatedAt</c> is refreshed on save, even when only a section changed.</summary>
    void MarkUpdated(Venue venue);

    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}
