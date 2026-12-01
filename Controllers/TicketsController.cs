using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ticketing_platform.Common;
using ticketing_platform.DTOs;
using ticketing_platform.Services;
using ticketing_platform.Services.Security;

namespace ticketing_platform.Controllers;

/// <summary>
/// Tickets of an event. The event's organizer (or an admin) generates them in batches, priced per section;
/// anyone can see which are free. In a section, only the lowest-numbered batch with free tickets is on sale.
/// </summary>
[Route("api/events/{eventId:guid}/tickets")]
[Tags("Tickets")]
public sealed class TicketsController(ITicketService ticketService) : ApiControllerBase
{
    /// <summary>
    /// Gets the tickets of the event per section of its venue: batches, free tickets and the batch on sale.
    /// A draft is only returned to its organizer or an admin.
    /// </summary>
    /// <param name="eventId">Event id.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="200">Ticket availability per section.</response>
    /// <response code="404">No event with this id, or it's a draft the caller can't see (<c>EventNotFound</c>).</response>
    [HttpGet]
    [AllowAnonymous]
    [ProducesResponseType<EventTicketsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<EventTicketsResponse>> GetAvailability(Guid eventId, CancellationToken cancellationToken)
    {
        var result = await ticketService.GetAvailabilityAsync(eventId, SessionClaims.GetCurrentUser(User), cancellationToken);
        return FromResult(result, availability => Ok(availability));
    }

    /// <summary>
    /// Gets one section of the event with its seat map: each seat with its ticket and whether it can be bought now.
    /// The seat list is empty for <c>general_admission</c> sections.
    /// </summary>
    /// <param name="eventId">Event id.</param>
    /// <param name="sectionId">Section id, from the event's venue.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="200">The section and its seats.</response>
    /// <response code="404">No event with this id or it's a draft the caller can't see (<c>EventNotFound</c>), or the venue has no such section (<c>VenueSectionNotFound</c>).</response>
    [HttpGet("sections/{sectionId:guid}")]
    [AllowAnonymous]
    [ProducesResponseType<SectionSeatsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<SectionSeatsResponse>> GetSectionSeats(
        Guid eventId, Guid sectionId, CancellationToken cancellationToken)
    {
        var result = await ticketService.GetSectionSeatsAsync(
            eventId, sectionId, SessionClaims.GetCurrentUser(User), cancellationToken);
        return FromResult(result, section => Ok(section));
    }

    /// <summary>
    /// Generates a new batch of tickets for each section in the body. A <c>general_admission</c> batch has
    /// <c>quantity</c> tickets (default: every place left); a <c>seated</c> batch has one ticket per seat that
    /// doesn't have one yet, optionally only in <c>rows</c>. Works on draft and published events that haven't started.
    /// </summary>
    /// <param name="eventId">Event id.</param>
    /// <param name="request">Sections, prices and quantities or rows.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="201">Batches created. The <c>Location</c> header points to the event's availability.</response>
    /// <response code="400">Invalid fields (<c>InvalidParameters</c>), a section that isn't in the event's venue (<c>InvalidSection</c>), or a batch that doesn't match its section's type or rows (<c>InvalidTicketBatch</c>).</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    /// <response code="403">Not an admin, or an organizer who didn't create the event (<c>Forbidden</c>).</response>
    /// <response code="404">No event with this id (<c>EventNotFound</c>).</response>
    /// <response code="409">The event is cancelled (<c>InvalidEventStatus</c>) or has started (<c>EventAlreadyStarted</c>), a section doesn't have that many places left (<c>SectionCapacityExceeded</c>), or another generation for the same section ran at the same time (<c>Conflict</c>).</response>
    [HttpPost]
    [Authorize(Policy = AuthorizationPolicies.AdminOrOrganizer)]
    [ProducesResponseType<IReadOnlyList<TicketBatchResponse>>(StatusCodes.Status201Created)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<IReadOnlyList<TicketBatchResponse>>> Generate(
        Guid eventId, [FromBody] GenerateTicketsRequest request, CancellationToken cancellationToken)
    {
        if (SessionClaims.GetCurrentUser(User) is not { } caller)
        {
            return Error(ErrorCode.Unauthorized);
        }

        var result = await ticketService.GenerateAsync(eventId, caller, request, cancellationToken);
        return FromResult(result, batches => CreatedAtAction(nameof(GetAvailability), new { eventId }, batches));
    }
}
