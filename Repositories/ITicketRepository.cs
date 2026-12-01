using Microsoft.EntityFrameworkCore.Storage;
using ticketing_platform.Models;

namespace ticketing_platform.Repositories;

/// <summary>
/// A batch of tickets and how many of its tickets are still free: available, or reserved with a hold that ran out.
/// </summary>
public sealed record TicketBatchStock(Guid BatchId, Guid SectionId, int Number, decimal Price, int Quantity, int Available);

/// <summary>
/// A seat of a section and its ticket for an event. The ticket fields are null when no batch includes the seat.
/// A reserved ticket whose hold ran out comes back as <see cref="TicketStatus.Available"/>.
/// </summary>
public sealed record SeatTicket(
    Guid SeatId, string RowLabel, int Number, Guid? TicketId, Guid? BatchId, decimal? Price, TicketStatus? Status);

/// <summary>
/// Data access for <see cref="Ticket"/> and <see cref="TicketBatch"/>. Tickets of deleted events are never returned.
/// Batches are only persisted after <see cref="SaveChangesAsync"/>; tickets are inserted in bulk with SQL, right away,
/// so generation runs inside <see cref="BeginTransactionAsync"/>.
/// </summary>
public interface ITicketRepository
{
    /// <summary>
    /// Gets the batches of the event (only of one section when <paramref name="sectionId"/> is set), by section and
    /// number. Free tickets are counted at <paramref name="now"/>.
    /// </summary>
    Task<IReadOnlyList<TicketBatchStock>> GetBatchStocksAsync(
        Guid eventId, DateTime now, Guid? sectionId = null, CancellationToken cancellationToken = default);

    /// <summary>Counts the seats of the section, in the given rows, that don't have a ticket for the event yet.</summary>
    Task<int> CountSeatsWithoutTicketAsync(
        Guid eventId, Guid sectionId, IReadOnlyCollection<string> rowLabels, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets every seat of the section with its ticket for the event, ordered by row position and number.
    /// Ticket statuses are read at <paramref name="now"/>.
    /// </summary>
    Task<IReadOnlyList<SeatTicket>> GetSeatMapAsync(
        Guid eventId, Guid sectionId, DateTime now, CancellationToken cancellationToken = default);

    /// <summary>Whether the event has any ticket.</summary>
    Task<bool> EventHasTicketsAsync(Guid eventId, CancellationToken cancellationToken = default);

    /// <summary>Whether any event, deleted or not, has tickets in the section. The rows still point to it.</summary>
    Task<bool> SectionHasTicketsAsync(Guid sectionId, CancellationToken cancellationToken = default);

    void AddBatch(TicketBatch batch);

    /// <summary>
    /// Inserts one ticket per seat of the batch's section, in the given rows, that doesn't have a ticket for the
    /// event yet. Runs right away. Returns how many tickets were inserted.
    /// </summary>
    Task<int> InsertSeatedTicketsAsync(
        TicketBatch batch, IReadOnlyCollection<string> rowLabels, CancellationToken cancellationToken = default);

    /// <summary>Inserts <see cref="TicketBatch.Quantity"/> tickets without a seat. Runs right away. Returns how many were inserted.</summary>
    Task<int> InsertGeneralAdmissionTicketsAsync(TicketBatch batch, CancellationToken cancellationToken = default);

    /// <summary>Deletes every ticket and batch of the event, right away. Used when a draft event is deleted.</summary>
    Task DeleteForEventAsync(Guid eventId, CancellationToken cancellationToken = default);

    Task<IDbContextTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default);

    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}
