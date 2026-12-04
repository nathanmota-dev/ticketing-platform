using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ticketing_platform.Common;
using ticketing_platform.Controllers.Filters;
using ticketing_platform.DTOs;
using ticketing_platform.Services;
using ticketing_platform.Services.Payments;
using ticketing_platform.Services.RateLimiting;
using ticketing_platform.Services.Security;

namespace ticketing_platform.Controllers;

/// <summary>
/// Buying tickets: reserve (held for 10 minutes), check out to pay at the payment provider, or cancel. A booking is only seen and
/// changed by its user and admins.
/// </summary>
[Route("api/bookings")]
[Tags("Bookings")]
[Authorize]
public sealed class BookingsController(IBookingService bookingService, IPaymentService paymentService) : ApiControllerBase
{
    /// <summary>
    /// Reserves tickets of one published event for 10 minutes: seats by ticket id, and general admission tickets by
    /// section and quantity (taken from the batch on sale). All or nothing: if any ticket isn't free, nothing is
    /// reserved. Up to 10 tickets per booking. Limited per user (<c>RateLimiting:Reserve</c>, 5 a minute by default).
    /// With the waiting queue on, needs its pass (<c>POST /api/waiting-queue</c>), and the pass lasts until the booking's
    /// hold ends.
    /// </summary>
    /// <param name="request">The event and the tickets.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="201">Pending booking created. Pay it (checkout) before <c>expiresAt</c>.</response>
    /// <response code="400">Invalid fields (<c>InvalidParameters</c>), or a ticket or section that can't be booked for this event (<c>InvalidTickets</c>).</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    /// <response code="403">No pass of the waiting queue: join it and wait to be admitted (<c>WaitingQueuePassRequired</c>).</response>
    /// <response code="404">No event with this id, or it's a draft the caller can't see (<c>EventNotFound</c>).</response>
    /// <response code="409">The event isn't published (<c>InvalidEventStatus</c>) or has started (<c>EventAlreadyStarted</c>), or some tickets aren't free anymore (<c>TicketsUnavailable</c>).</response>
    /// <response code="429">Too many reserves by this user; try again after the <c>Retry-After</c> seconds (<c>TooManyRequests</c>).</response>
    [HttpPost]
    [UserRateLimit(RateLimitPolicies.Reserve)]
    [RequiresWaitingQueuePass]
    [ProducesResponseType<BookingResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status429TooManyRequests)]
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
    /// Starts paying a pending booking: creates the charge at the payment provider (card or Pix) and returns what the
    /// front end needs to pay it. Calling it again returns the same charge. The booking is confirmed later by the
    /// provider's webhook; poll <c>GET /api/bookings/{id}</c> until it's <c>confirmed</c>.
    /// </summary>
    /// <param name="id">Booking id.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="200">The charge to pay.</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    /// <response code="404">No booking with this id, or it belongs to another user (<c>BookingNotFound</c>).</response>
    /// <response code="409">The booking expired (<c>BookingExpired</c>), isn't pending (<c>InvalidBookingStatus</c>), its event isn't published anymore (<c>InvalidEventStatus</c>), its total is below the smallest charge (<c>BookingBelowMinimumCharge</c>), less than a minute is left on its hold (<c>HoldTooShort</c>), or its payment is being confirmed (<c>Conflict</c>).</response>
    /// <response code="502">The payment provider failed; nothing was charged, try again (<c>PaymentProviderUnavailable</c>).</response>
    [HttpPost("{id:guid}/checkout")]
    [ProducesResponseType<CheckoutResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<CheckoutResponse>> Checkout(Guid id, CancellationToken cancellationToken)
    {
        if (SessionClaims.GetCurrentUser(User) is not { } caller)
        {
            return Error(ErrorCode.Unauthorized);
        }

        var result = await paymentService.CheckoutAsync(id, caller, cancellationToken);
        return FromResult(result, checkout => Ok(checkout));
    }

    /// <summary>
    /// Cancels a pending booking and puts its tickets back on sale. Its pending payment is cancelled at Stripe first, so
    /// it can't be paid anymore. A confirmed booking can't be cancelled.
    /// </summary>
    /// <param name="id">Booking id.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="200">The cancelled booking.</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    /// <response code="404">No booking with this id, or it belongs to another user (<c>BookingNotFound</c>).</response>
    /// <response code="409">The booking expired (<c>BookingExpired</c>), isn't pending (<c>InvalidBookingStatus</c>), was already paid at Stripe and is being confirmed (<c>PaymentInProgress</c>), or another confirm or cancel ran at the same time (<c>Conflict</c>).</response>
    /// <response code="502">Stripe couldn't cancel the payment; the booking wasn't cancelled. Try again (<c>PaymentProviderUnavailable</c>).</response>
    [HttpPost("{id:guid}/cancel")]
    [ProducesResponseType<BookingResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status502BadGateway)]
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
