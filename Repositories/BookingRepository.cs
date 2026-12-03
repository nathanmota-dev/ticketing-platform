using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using ticketing_platform.Data;
using ticketing_platform.Models;

namespace ticketing_platform.Repositories;

public sealed class BookingRepository(AppDbContext dbContext) : IBookingRepository
{
    // How the statuses are stored (HasConversion<string>), for the SQL updates.
    private static readonly string Available = nameof(TicketStatus.Available);
    private static readonly string Reserved = nameof(TicketStatus.Reserved);
    private static readonly string Sold = nameof(TicketStatus.Sold);
    private static readonly string Pending = nameof(BookingStatus.Pending);
    private static readonly string Expired = nameof(BookingStatus.Expired);

    public void Add(Booking booking) => dbContext.Bookings.Add(booking);

    public Task<Booking?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        dbContext.Bookings
            .Include(b => b.Event)
            .Include(b => b.Items)
            .FirstOrDefaultAsync(b => b.Id == id, cancellationToken);

    public async Task<(IReadOnlyList<Booking> Items, int Total)> ListForUserAsync(
        Guid userId, BookingStatus? status, int skip, int take, CancellationToken cancellationToken = default)
    {
        var query = dbContext.Bookings.AsNoTracking().Where(b => b.UserId == userId);

        if (status is not null)
        {
            query = query.Where(b => b.Status == status);
        }

        var total = await query.CountAsync(cancellationToken);
        var items = await query
            .Include(b => b.Event)
            .Include(b => b.Items)
            .OrderByDescending(b => b.CreatedAt)
            .ThenBy(b => b.Id)
            .Skip(skip)
            .Take(take)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);

        return (items, total);
    }

    public async Task<IReadOnlyList<BookingItemDetail>> GetItemDetailsAsync(
        Guid bookingId, CancellationToken cancellationToken = default)
    {
        // Ordered in the DTO; projected to an anonymous type because EF can't translate the record's constructor here.
        var items = await (
                from i in dbContext.BookingItems.AsNoTracking()
                where i.BookingId == bookingId
                join t in dbContext.Tickets on i.TicketId equals t.Id
                join s in dbContext.VenueSections.IgnoreQueryFilters() on t.SectionId equals s.Id
                join seat in dbContext.Seats.IgnoreQueryFilters() on t.SeatId equals (Guid?)seat.Id into seats
                from seat in seats.DefaultIfEmpty()
                select new
                {
                    i.TicketId,
                    t.SectionId,
                    SectionName = s.Name,
                    SeatId = (Guid?)seat.Id,
                    RowLabel = seat.RowLabel,
                    RowPosition = (int?)seat.RowPosition,
                    SeatNumber = (int?)seat.Number,
                    i.Price
                })
            .ToListAsync(cancellationToken);

        return items
            .Select(i => new BookingItemDetail(
                i.TicketId, i.SectionId, i.SectionName, i.SeatId, i.RowLabel, i.RowPosition, i.SeatNumber, i.Price))
            .ToList();
    }

    public async Task<IReadOnlyList<ReserveCandidate>> GetReserveCandidatesAsync(
        IReadOnlyCollection<Guid> ticketIds, CancellationToken cancellationToken = default)
    {
        var tickets = await dbContext.Tickets
            .AsNoTracking()
            .Where(t => ticketIds.Contains(t.Id))
            .Select(t => new { t.Id, t.EventId, t.SectionId, t.SeatId, t.BatchId })
            .ToListAsync(cancellationToken);

        return tickets.Select(t => new ReserveCandidate(t.Id, t.EventId, t.SectionId, t.SeatId, t.BatchId)).ToList();
    }

    public Task<int> ReserveTicketsAsync(
        Guid bookingId, IReadOnlyCollection<Guid> ticketIds, DateTime expiresAt, DateTime now,
        CancellationToken cancellationToken = default)
    {
        var ids = ticketIds.ToArray();

        // Conditional update: a ticket another request holds (and whose hold hasn't run out) doesn't match, so two
        // requests never both get it. SKIP LOCKED: a row another transaction is changing right now counts as taken,
        // so this request gives up at once instead of holding a connection in the lock queue. If that transaction
        // rolls back, this user got a 409 for a ticket that ended free and simply tries again.
        return dbContext.Database.ExecuteSqlAsync(
            $"""
             UPDATE tickets
             SET status = {Reserved}, booking_id = {bookingId}, reserved_until = {expiresAt}
             WHERE id IN (
                 SELECT id
                 FROM tickets
                 WHERE id = ANY({ids})
                   AND (status = {Available} OR (status = {Reserved} AND reserved_until < {now}))
                 FOR UPDATE SKIP LOCKED
             )
             """,
            cancellationToken);
    }

    public Task<int> ReserveGeneralAdmissionAsync(
        Guid bookingId, Guid eventId, Guid sectionId, int quantity, DateTime expiresAt, DateTime now,
        CancellationToken cancellationToken = default) =>
        // SKIP LOCKED: concurrent buyers of the same section take different rows instead of queueing on the same ones.
        dbContext.Database.ExecuteSqlAsync(
            $"""
             WITH current_batch AS (
                 SELECT b.id
                 FROM ticket_batches b
                 WHERE b.event_id = {eventId}
                   AND b.section_id = {sectionId}
                   AND EXISTS (
                       SELECT 1 FROM tickets t
                       WHERE t.batch_id = b.id
                         AND (t.status = {Available} OR (t.status = {Reserved} AND t.reserved_until < {now})))
                 ORDER BY b.number
                 LIMIT 1
             ),
             picked AS (
                 SELECT t.id
                 FROM tickets t
                 WHERE t.batch_id = (SELECT id FROM current_batch)
                   AND (t.status = {Available} OR (t.status = {Reserved} AND t.reserved_until < {now}))
                 ORDER BY t.id
                 LIMIT {quantity}
                 FOR UPDATE SKIP LOCKED
             )
             UPDATE tickets
             SET status = {Reserved}, booking_id = {bookingId}, reserved_until = {expiresAt}
             FROM picked
             WHERE tickets.id = picked.id
             """,
            cancellationToken);

    public async Task<(int Count, decimal Total)> InsertItemsAsync(
        Guid bookingId, CancellationToken cancellationToken = default)
    {
        await dbContext.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO booking_items (booking_id, ticket_id, price)
             SELECT {bookingId}, t.id, t.price
             FROM tickets t
             WHERE t.booking_id = {bookingId}
             """,
            cancellationToken);

        var items = dbContext.BookingItems.Where(i => i.BookingId == bookingId);
        return (await items.CountAsync(cancellationToken), await items.SumAsync(i => i.Price, cancellationToken));
    }

    public Task<int> SellTicketsAsync(Guid bookingId, CancellationToken cancellationToken = default) =>
        dbContext.Database.ExecuteSqlAsync(
            $"""
             UPDATE tickets
             SET status = {Sold}, reserved_until = NULL
             WHERE booking_id = {bookingId} AND status = {Reserved}
             """,
            cancellationToken);

    public async Task<IReadOnlyList<ReleasedTicket>> ReleaseTicketsAsync(
        Guid bookingId, CancellationToken cancellationToken = default) =>
        await dbContext.Database
            .SqlQuery<ReleasedTicket>(
                $"""
                 UPDATE tickets
                 SET status = {Available}, booking_id = NULL, reserved_until = NULL
                 WHERE booking_id = {bookingId} AND status = {Reserved}
                 RETURNING id AS ticket_id, section_id, seat_id
                 """)
            .ToListAsync(cancellationToken);

    public async Task ExpireDueForUserAsync(Guid userId, DateTime now, CancellationToken cancellationToken = default)
    {
        await dbContext.Database.ExecuteSqlAsync(
            $"""
             UPDATE tickets t
             SET status = {Available}, booking_id = NULL, reserved_until = NULL
             FROM bookings b
             WHERE t.booking_id = b.id
               AND t.status = {Reserved}
               AND b.user_id = {userId}
               AND b.status = {Pending}
               AND b.expires_at <= {now}
             """,
            cancellationToken);

        await dbContext.Database.ExecuteSqlAsync(
            $"""
             UPDATE bookings
             SET status = {Expired}
             WHERE user_id = {userId} AND status = {Pending} AND expires_at <= {now}
             """,
            cancellationToken);
    }

    public Task<IDbContextTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default) =>
        dbContext.Database.BeginTransactionAsync(cancellationToken);

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        dbContext.SaveChangesAsync(cancellationToken);
}
