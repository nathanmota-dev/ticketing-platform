using ticketing_platform.Common;
using ticketing_platform.DTOs;
using ticketing_platform.Services.Security;

namespace ticketing_platform.Services;

/// <summary>
/// Business rules for the purchase. A user reserves tickets of one published event (held for 10 minutes), then
/// confirms with a payment or cancels. A booking is only seen and changed by its user and admins; to anyone else it
/// doesn't exist. There is no job: a pending booking whose hold ran out is marked expired when it's read or changed,
/// and its tickets already count as free for the next reserve.
/// </summary>
public interface IBookingService
{
    /// <summary>
    /// Creates a pending booking holding the requested tickets until 10 minutes from now: the seats by ticket id, and
    /// general admission tickets by quantity from the section's batch on sale. All or nothing: if any ticket isn't
    /// free, nothing is reserved. The seats are first locked in Redis (<see cref="Locking.ITicketLockService"/>), so a
    /// user who loses the race for a seat is refused before the database; PostgreSQL still has the final say. Fails with <see cref="ErrorCode.EventNotFound"/>,
    /// <see cref="ErrorCode.InvalidEventStatus"/>, <see cref="ErrorCode.EventAlreadyStarted"/>,
    /// <see cref="ErrorCode.InvalidTickets"/> or <see cref="ErrorCode.TicketsUnavailable"/>.
    /// </summary>
    Task<ServiceResult<BookingResponse>> ReserveAsync(
        CurrentUser caller, CreateBookingRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Charges the booking and sells its tickets. Fails with <see cref="ErrorCode.BookingNotFound"/>,
    /// <see cref="ErrorCode.BookingExpired"/>, <see cref="ErrorCode.InvalidBookingStatus"/>,
    /// <see cref="ErrorCode.InvalidEventStatus"/>, <see cref="ErrorCode.PaymentDeclined"/> or
    /// <see cref="ErrorCode.Conflict"/> (another confirm or cancel of the booking ran at the same time).
    /// </summary>
    Task<ServiceResult<BookingResponse>> ConfirmAsync(
        Guid id, CurrentUser caller, ConfirmBookingRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Cancels a pending booking and puts its tickets back on sale. A confirmed booking can't be cancelled (refunds
    /// come with Stripe). Fails with <see cref="ErrorCode.BookingNotFound"/>, <see cref="ErrorCode.BookingExpired"/>
    /// or <see cref="ErrorCode.InvalidBookingStatus"/>.
    /// </summary>
    Task<ServiceResult<BookingResponse>> CancelAsync(Guid id, CurrentUser caller, CancellationToken cancellationToken = default);

    /// <summary>Gets a booking with its tickets. Fails with <see cref="ErrorCode.BookingNotFound"/>.</summary>
    Task<ServiceResult<BookingResponse>> GetByIdAsync(Guid id, CurrentUser caller, CancellationToken cancellationToken = default);

    /// <summary>Gets one page of the caller's bookings, newest first, optionally only in one status.</summary>
    Task<ServiceResult<PagedResponse<BookingSummaryResponse>>> ListMineAsync(
        CurrentUser caller, BookingQuery query, CancellationToken cancellationToken = default);
}
