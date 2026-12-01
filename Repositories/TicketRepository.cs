using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using ticketing_platform.Data;
using ticketing_platform.Models;

namespace ticketing_platform.Repositories;

public sealed class TicketRepository(AppDbContext dbContext) : ITicketRepository
{
    // How the status is stored (HasConversion<string>), for the bulk inserts.
    private static readonly string AvailableStatus = nameof(TicketStatus.Available);

    public async Task<IReadOnlyList<TicketBatchStock>> GetBatchStocksAsync(
        Guid eventId, DateTime now, Guid? sectionId = null, CancellationToken cancellationToken = default)
    {
        var query = dbContext.TicketBatches.AsNoTracking().Where(b => b.EventId == eventId);

        if (sectionId is not null)
        {
            query = query.Where(b => b.SectionId == sectionId);
        }

        // Ordered on an anonymous type: EF can't translate an OrderBy over the record's constructor.
        var batches = await query
            .Select(b => new
            {
                b.Id,
                b.SectionId,
                b.Number,
                b.Price,
                b.Quantity,
                // A reserved ticket whose hold ran out is free: the next reserve takes it back.
                Available = dbContext.Tickets.Count(t =>
                    t.BatchId == b.Id
                    && (t.Status == TicketStatus.Available
                        || (t.Status == TicketStatus.Reserved && t.ReservedUntil < now)))
            })
            .OrderBy(b => b.SectionId)
            .ThenBy(b => b.Number)
            .ToListAsync(cancellationToken);

        return batches
            .Select(b => new TicketBatchStock(b.Id, b.SectionId, b.Number, b.Price, b.Quantity, b.Available))
            .ToList();
    }

    public Task<int> CountSeatsWithoutTicketAsync(
        Guid eventId, Guid sectionId, IReadOnlyCollection<string> rowLabels, CancellationToken cancellationToken = default) =>
        dbContext.Seats.CountAsync(
            s => s.SectionId == sectionId
                && rowLabels.Contains(s.RowLabel)
                && !dbContext.Tickets.IgnoreQueryFilters().Any(t => t.EventId == eventId && t.SeatId == s.Id),
            cancellationToken);

    public async Task<IReadOnlyList<SeatTicket>> GetSeatMapAsync(
        Guid eventId, Guid sectionId, DateTime now, CancellationToken cancellationToken = default)
    {
        var seats = await (
                from s in dbContext.Seats.AsNoTracking()
                where s.SectionId == sectionId
                join t in dbContext.Tickets.AsNoTracking().Where(t => t.EventId == eventId)
                    on (Guid?)s.Id equals t.SeatId into tickets
                from t in tickets.DefaultIfEmpty()
                orderby s.RowPosition, s.Number
                select new
                {
                    SeatId = s.Id,
                    s.RowLabel,
                    s.Number,
                    TicketId = (Guid?)t.Id,
                    BatchId = (Guid?)t.BatchId,
                    Price = (decimal?)t.Price,
                    Status = t.Status == TicketStatus.Reserved && t.ReservedUntil < now
                        ? TicketStatus.Available
                        : (TicketStatus?)t.Status
                })
            .ToListAsync(cancellationToken);

        return seats
            .Select(s => new SeatTicket(s.SeatId, s.RowLabel, s.Number, s.TicketId, s.BatchId, s.Price, s.Status))
            .ToList();
    }

    public Task<bool> EventHasTicketsAsync(Guid eventId, CancellationToken cancellationToken = default) =>
        dbContext.Tickets.AnyAsync(t => t.EventId == eventId, cancellationToken);

    public Task<bool> SectionHasTicketsAsync(Guid sectionId, CancellationToken cancellationToken = default) =>
        dbContext.Tickets.IgnoreQueryFilters().AnyAsync(t => t.SectionId == sectionId, cancellationToken);

    public void AddBatch(TicketBatch batch) => dbContext.TicketBatches.Add(batch);

    public Task<int> InsertSeatedTicketsAsync(
        TicketBatch batch, IReadOnlyCollection<string> rowLabels, CancellationToken cancellationToken = default)
    {
        var rows = rowLabels.ToArray();

        // Set-based: a section can have thousands of seats, so the tickets never go through the change tracker.
        return dbContext.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO tickets (id, event_id, section_id, seat_id, batch_id, price, status)
             SELECT uuidv7(), {batch.EventId}, s.section_id, s.id, {batch.Id}, {batch.Price}, {AvailableStatus}
             FROM seats s
             WHERE s.section_id = {batch.SectionId}
               AND s.row_label = ANY({rows})
               AND NOT EXISTS (SELECT 1 FROM tickets t WHERE t.event_id = {batch.EventId} AND t.seat_id = s.id)
             ORDER BY s.row_position, s.number
             """,
            cancellationToken);
    }

    public Task<int> InsertGeneralAdmissionTicketsAsync(TicketBatch batch, CancellationToken cancellationToken = default) =>
        dbContext.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO tickets (id, event_id, section_id, seat_id, batch_id, price, status)
             SELECT uuidv7(), {batch.EventId}, {batch.SectionId}, NULL, {batch.Id}, {batch.Price}, {AvailableStatus}
             FROM generate_series(1, {batch.Quantity})
             """,
            cancellationToken);

    public async Task DeleteForEventAsync(Guid eventId, CancellationToken cancellationToken = default)
    {
        await dbContext.Tickets.IgnoreQueryFilters().Where(t => t.EventId == eventId).ExecuteDeleteAsync(cancellationToken);
        await dbContext.TicketBatches.IgnoreQueryFilters().Where(b => b.EventId == eventId).ExecuteDeleteAsync(cancellationToken);
    }

    public Task<IDbContextTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default) =>
        dbContext.Database.BeginTransactionAsync(cancellationToken);

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        dbContext.SaveChangesAsync(cancellationToken);
}
