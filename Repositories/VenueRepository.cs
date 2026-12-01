using Microsoft.EntityFrameworkCore;
using ticketing_platform.Common;
using ticketing_platform.Data;
using ticketing_platform.Models;

namespace ticketing_platform.Repositories;

public sealed class VenueRepository(AppDbContext dbContext) : IVenueRepository
{
    public Task<Venue?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        dbContext.Venues
            .Include(v => v.Sections)
            .FirstOrDefaultAsync(v => v.Id == id, cancellationToken);

    public async Task<(IReadOnlyList<Venue> Items, int Total)> ListAsync(
        string? search, string? city, int skip, int take, CancellationToken cancellationToken = default)
    {
        var query = dbContext.Venues.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = LikePattern.Contains(search);
            query = query.Where(v => EF.Functions.ILike(v.Name, pattern));
        }

        if (!string.IsNullOrWhiteSpace(city))
        {
            var pattern = LikePattern.Escape(city.Trim());
            query = query.Where(v => EF.Functions.ILike(v.City, pattern));
        }

        var total = await query.CountAsync(cancellationToken);

        var items = await query
            .Include(v => v.Sections)
            .OrderBy(v => v.Name)
            .ThenBy(v => v.Id)
            .Skip(skip)
            .Take(take)
            .ToListAsync(cancellationToken);

        return (items, total);
    }

    public async Task<IReadOnlyList<SeatRowSummary>> GetRowSummariesAsync(
        Guid venueId, CancellationToken cancellationToken = default)
    {
        // Ordered on an anonymous type: EF can't translate an OrderBy over the record's constructor.
        var rows = await dbContext.Seats
            .Where(s => s.Section.VenueId == venueId)
            .GroupBy(s => new { s.SectionId, s.RowPosition, s.RowLabel })
            .Select(g => new { g.Key.SectionId, g.Key.RowPosition, g.Key.RowLabel, SeatCount = g.Count() })
            .OrderBy(r => r.SectionId)
            .ThenBy(r => r.RowPosition)
            .ToListAsync(cancellationToken);

        return rows.Select(r => new SeatRowSummary(r.SectionId, r.RowPosition, r.RowLabel, r.SeatCount)).ToList();
    }

    public void Add(Venue venue) => dbContext.Venues.Add(venue);

    public void AddSection(VenueSection section) => dbContext.VenueSections.Add(section);

    public void RemoveSection(VenueSection section) => dbContext.VenueSections.Remove(section);

    public async Task RemoveSeatsAsync(Guid sectionId, CancellationToken cancellationToken = default)
    {
        // Loaded and removed through the change tracker (not ExecuteDelete), so the delete only
        // happens in the same SaveChanges as the rest of the change.
        var seats = await dbContext.Seats.Where(s => s.SectionId == sectionId).ToListAsync(cancellationToken);
        dbContext.Seats.RemoveRange(seats);
    }

    public void AddSeats(IEnumerable<Seat> seats) => dbContext.Seats.AddRange(seats);

    public void MarkUpdated(Venue venue) => dbContext.Entry(venue).State = EntityState.Modified;

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        dbContext.SaveChangesAsync(cancellationToken);
}
