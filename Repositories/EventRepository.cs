using Microsoft.EntityFrameworkCore;
using ticketing_platform.Common;
using ticketing_platform.Data;
using ticketing_platform.Models;

namespace ticketing_platform.Repositories;

public sealed class EventRepository(AppDbContext dbContext) : IEventRepository
{
    public Task<Event?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        dbContext.Events
            .Include(e => e.Venue)
            .FirstOrDefaultAsync(e => e.Id == id, cancellationToken);

    public async Task<(IReadOnlyList<Event> Items, int Total)> ListPublishedAsync(
        string? search, string? city, string? category, DateTime from, DateTime? to, int skip, int take,
        CancellationToken cancellationToken = default)
    {
        var query = dbContext.Events
            .AsNoTracking()
            .Where(e => e.Status == EventStatus.Published && e.StartsAt >= from);

        if (to is not null)
        {
            query = query.Where(e => e.StartsAt < to);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = LikePattern.Contains(search);
            query = query.Where(e => EF.Functions.ILike(e.Name, pattern));
        }

        if (!string.IsNullOrWhiteSpace(city))
        {
            var pattern = LikePattern.Escape(city.Trim());
            query = query.Where(e => EF.Functions.ILike(e.Venue.City, pattern));
        }

        if (!string.IsNullOrWhiteSpace(category))
        {
            var pattern = LikePattern.Escape(category.Trim());
            query = query.Where(e => EF.Functions.ILike(e.Category, pattern));
        }

        var total = await query.CountAsync(cancellationToken);

        var items = await query
            .Include(e => e.Venue)
            .OrderBy(e => e.StartsAt)
            .ThenBy(e => e.Id)
            .Skip(skip)
            .Take(take)
            .ToListAsync(cancellationToken);

        return (items, total);
    }

    public async Task<(IReadOnlyList<Event> Items, int Total)> ListByOrganizerAsync(
        Guid organizerId, EventStatus? status, int skip, int take, CancellationToken cancellationToken = default)
    {
        var query = dbContext.Events.AsNoTracking().Where(e => e.OrganizerId == organizerId);

        if (status is not null)
        {
            query = query.Where(e => e.Status == status);
        }

        var total = await query.CountAsync(cancellationToken);

        var items = await query
            .Include(e => e.Venue)
            .OrderByDescending(e => e.StartsAt)
            .ThenBy(e => e.Id)
            .Skip(skip)
            .Take(take)
            .ToListAsync(cancellationToken);

        return (items, total);
    }

    public Task<bool> HasUpcomingEventsAsync(Guid venueId, DateTime now, CancellationToken cancellationToken = default) =>
        dbContext.Events.AnyAsync(
            e => e.VenueId == venueId && e.Status != EventStatus.Cancelled && e.StartsAt > now,
            cancellationToken);

    public void Add(Event ev) => dbContext.Events.Add(ev);

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        dbContext.SaveChangesAsync(cancellationToken);
}
