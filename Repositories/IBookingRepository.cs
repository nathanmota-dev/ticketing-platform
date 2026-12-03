using Microsoft.EntityFrameworkCore.Storage;
using ticketing_platform.Models;

namespace ticketing_platform.Repositories;

/// <summary>
/// A requested ticket, with what the reserve checks before holding it.
/// </summary>
public sealed record ReserveCandidate(Guid TicketId, Guid EventId, Guid SectionId, Guid? SeatId, Guid BatchId);

/// <summary>
/// A ticket a booking let go of, with where it is, to announce the seat as free again. <c>SeatId</c> is null in
/// general admission.
/// </summary>
public sealed record ReleasedTicket(Guid TicketId, Guid SectionId, Guid? SeatId);

/// <summary>
/// A ticket of a booking with its section and seat, for the response. The seat fields are null in general admission.
/// </summary>
public sealed record BookingItemDetail(
    Guid TicketId, Guid SectionId, string SectionName, Guid? SeatId, string? RowLabel, int? RowPosition, int? SeatNumber,
    decimal Price);

/// <summary>
/// Data access for <see cref="Booking"/> and <see cref="BookingItem"/>, and the ticket updates of the purchase.
/// Bookings are only persisted after <see cref="SaveChangesAsync"/>. The ticket updates are SQL that runs right away
/// and is conditional, so two requests can never hold the same ticket: callers run them inside
/// <see cref="BeginTransactionAsync"/> and roll back when fewer rows than expected change.
/// </summary>
public interface IBookingRepository
{
    void Add(Booking booking);

    /// <summary>Gets a booking with its event and items (tracked), or null if it doesn't exist.</summary>
    Task<Booking?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Gets one page of the user's bookings with their event and items, newest first.</summary>
    /// <param name="userId">The user.</param>
    /// <param name="status">Only bookings in this status. Null returns all.</param>
    /// <param name="skip">Rows to skip.</param>
    /// <param name="take">Rows to return.</param>
    /// <param name="cancellationToken"></param>
    Task<(IReadOnlyList<Booking> Items, int Total)> ListForUserAsync(
        Guid userId, BookingStatus? status, int skip, int take, CancellationToken cancellationToken = default);

    /// <summary>Gets the items of the booking with their section and seat.</summary>
    Task<IReadOnlyList<BookingItemDetail>> GetItemDetailsAsync(Guid bookingId, CancellationToken cancellationToken = default);

    /// <summary>Gets the tickets with the given ids that exist (of any event).</summary>
    Task<IReadOnlyList<ReserveCandidate>> GetReserveCandidatesAsync(
        IReadOnlyCollection<Guid> ticketIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Holds the given tickets for the booking until <paramref name="expiresAt"/>, but only the ones that are free at
    /// <paramref name="now"/> (available, or reserved with a hold that ran out). Runs right away. Returns how many
    /// tickets it held.
    /// </summary>
    Task<int> ReserveTicketsAsync(
        Guid bookingId, IReadOnlyCollection<Guid> ticketIds, DateTime expiresAt, DateTime now,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Holds up to <paramref name="quantity"/> free tickets of the section's batch on sale (the lowest-numbered batch
    /// with free tickets) for the booking. Rows another request is holding are skipped, not waited for. Runs right
    /// away. Returns how many tickets it held.
    /// </summary>
    Task<int> ReserveGeneralAdmissionAsync(
        Guid bookingId, Guid eventId, Guid sectionId, int quantity, DateTime expiresAt, DateTime now,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Records every ticket the booking holds as an item, at the ticket's price. Runs right away.
    /// Returns how many items and their total.
    /// </summary>
    Task<(int Count, decimal Total)> InsertItemsAsync(Guid bookingId, CancellationToken cancellationToken = default);

    /// <summary>Marks the tickets the booking still holds as sold. Runs right away. Returns how many.</summary>
    Task<int> SellTicketsAsync(Guid bookingId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Puts the tickets the booking still holds (reserved) back on sale. Runs right away. Returns the tickets it
    /// released (none that someone else took after the hold ran out).
    /// </summary>
    Task<IReadOnlyList<ReleasedTicket>> ReleaseTicketsAsync(Guid bookingId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks the user's pending bookings whose hold ran out at <paramref name="now"/> as expired and puts their tickets
    /// back on sale. Runs right away.
    /// </summary>
    Task ExpireDueForUserAsync(Guid userId, DateTime now, CancellationToken cancellationToken = default);

    Task<IDbContextTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default);

    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}
