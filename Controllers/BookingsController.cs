using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ticketing_platform.Common;
using ticketing_platform.DTOs;
using ticketing_platform.Services;
using ticketing_platform.Services.Security;

namespace ticketing_platform.Controllers;

/// <summary>
/// Buying tickets: reserve (held for 10 minutes), confirm with a payment, or cancel. A booking is only seen and
/// changed by its user and admins.
/// </summary>
[Route("api/bookings")]
[Tags("Bookings")]
[Authorize]
public sealed class BookingsController(IBookingService bookingService) : ApiControllerBase
{
    /// <summary>
    /// Reserves tickets of one published event for 10 minutes: seats by ticket id, and general admission tickets by
    /// section and quantity (taken from the batch on sale). All or nothing: if any ticket isn't free, nothing is
    /// reserved. Up to 10 tickets per booking.
    /// </summary>
    /// <param name="request">The event and the tickets.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="201">Pending booking created. Confirm it before <c>expiresAt</c>.</response>
    /// <response code="400">Invalid fields (<c>InvalidParameters</c>), or a ticket or section that can't be booked for this event (<c>InvalidTickets</c>).</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    /// <response code="404">No event with this id, or it's a draft the caller can't see (<c>EventNotFound</c>).</response>
    /// <response code="409">The event isn't published (<c>InvalidEventStatus</c>) or has started (<c>EventAlreadyStarted</c>), or some tickets aren't free anymore (<c>TicketsUnavailable</c>).</response>
    [HttpPost]
    [ProducesResponseType<BookingResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<BookingResponse>> Reserve(
        [FromBody] CreateBookingRequest request, CancellationToken cancellationToken)
    {
        if (SessionClaims.GetCurrentUser(User) is not { } caller)
        {
            return Error(ErrorCode.Unauthorized);
        }

        var result = await bookingService.ReserveAsync(caller, request, cancellationToken);
        return FromResult(result, booking => CreatedAtAction(nameof(GetById), new { id = booking.Id }, booking));
    }

    /// <summary>
    /// Pays a pending booking and sells its tickets. The payment is fake for now and always approved; the card data
    /// is never stored.
    /// </summary>
    /// <param name="id">Booking id.</param>
    /// <param name="request">Payment details.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="200">The confirmed booking.</response>
    /// <response code="400">Invalid fields (<c>InvalidParameters</c>).</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    /// <response code="402">The payment was declined (<c>PaymentDeclined</c>).</response>
    /// <response code="404">No booking with this id, or it belongs to another user (<c>BookingNotFound</c>).</response>
    /// <response code="409">The booking expired (<c>BookingExpired</c>), isn't pending (<c>InvalidBookingStatus</c>), its event isn't published anymore (<c>InvalidEventStatus</c>), or another confirm or cancel ran at the same time (<c>Conflict</c>).</response>
    [HttpPost("{id:guid}/confirm")]
    [ProducesResponseType<BookingResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status402PaymentRequired)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<BookingResponse>> Confirm(
        Guid id, [FromBody] ConfirmBookingRequest request, CancellationToken cancellationToken)
    {
        if (SessionClaims.GetCurrentUser(User) is not { } caller)
        {
            return Error(ErrorCode.Unauthorized);
        }

        var result = await bookingService.ConfirmAsync(id, caller, request, cancellationToken);
        return FromResult(result, booking => Ok(booking));
    }

    /// <summary>
    /// Cancels a pending booking and puts its tickets back on sale. A confirmed booking can't be cancelled.
    /// </summary>
    /// <param name="id">Booking id.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="200">The cancelled booking.</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    /// <response code="404">No booking with this id, or it belongs to another user (<c>BookingNotFound</c>).</response>
    /// <response code="409">The booking expired (<c>BookingExpired</c>), isn't pending (<c>InvalidBookingStatus</c>), or another confirm or cancel ran at the same time (<c>Conflict</c>).</response>
    [HttpPost("{id:guid}/cancel")]
    [ProducesResponseType<BookingResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<BookingResponse>> Cancel(Guid id, CancellationToken cancellationToken)
    {
        if (SessionClaims.GetCurrentUser(User) is not { } caller)
        {
            return Error(ErrorCode.Unauthorized);
        }

        var result = await bookingService.CancelAsync(id, caller, cancellationToken);
        return FromResult(result, booking => Ok(booking));
    }

    /// <summary>
    /// Gets the caller's bookings ("my purchases"), newest first, in any status unless filtered.
    /// </summary>
    /// <param name="query">Status and pagination.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="200">The requested page of bookings.</response>
    /// <response code="400">Invalid status, page or page size (<c>InvalidParameters</c>).</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    [HttpGet("me")]
    [ProducesResponseType<PagedResponse<BookingSummaryResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<PagedResponse<BookingSummaryResponse>>> Mine(
        [FromQuery] BookingQuery query, CancellationToken cancellationToken)
    {
        if (SessionClaims.GetCurrentUser(User) is not { } caller)
        {
            return Error(ErrorCode.Unauthorized);
        }

        var result = await bookingService.ListMineAsync(caller, query, cancellationToken);
        return FromResult(result, page => Ok(page));
    }

    /// <summary>
    /// Gets a booking with its tickets.
    /// </summary>
    /// <param name="id">Booking id.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="200">The booking.</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    /// <response code="404">No booking with this id, or it belongs to another user (<c>BookingNotFound</c>).</response>
    [HttpGet("{id:guid}")]
    [ProducesResponseType<BookingResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<BookingResponse>> GetById(Guid id, CancellationToken cancellationToken)
    {
        if (SessionClaims.GetCurrentUser(User) is not { } caller)
        {
            return Error(ErrorCode.Unauthorized);
        }

        var result = await bookingService.GetByIdAsync(id, caller, cancellationToken);
        return FromResult(result, booking => Ok(booking));
    }
}
