using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ticketing_platform.Common;
using ticketing_platform.Controllers.Filters;
using ticketing_platform.DTOs;
using ticketing_platform.Services;
using ticketing_platform.Services.Security;

namespace ticketing_platform.Controllers;

/// <summary>
/// Events and their status (draft, published, cancelled). Anyone can read published and cancelled events.
/// Admins and organizers create events, and an organizer only changes the events they created.
/// </summary>
[Route("api/events")]
[Tags("Events")]
public sealed class EventsController(IEventService eventService) : ApiControllerBase
{
    /// <summary>
    /// Lists published events one page at a time, ordered by start date. Without <c>from</c>, only events that
    /// haven't started yet are listed.
    /// </summary>
    /// <param name="query">Search term, city, category, date range and pagination.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="200">The requested page of events.</response>
    /// <response code="400">Page or page size is out of range, or <c>to</c> isn't after <c>from</c> (<c>InvalidParameters</c>).</response>
    [HttpGet]
    [AllowAnonymous]
    [EdgeCache(EdgeCacheAttribute.EventSeconds)]
    [ProducesResponseType<PagedResponse<EventSummaryResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResponse<EventSummaryResponse>>> List(
        [FromQuery] EventQuery query, CancellationToken cancellationToken)
    {
        var result = await eventService.ListAsync(query, cancellationToken);
        return FromResult(result, page => Ok(page));
    }

    /// <summary>
    /// Lists the logged-in user's own events in any status, newest start date first. It's where an organizer
    /// finds their drafts.
    /// </summary>
    /// <param name="query">Status and pagination.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="200">The requested page of events.</response>
    /// <response code="400">Invalid status, page or page size (<c>InvalidParameters</c>).</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    /// <response code="403">The logged-in user isn't an admin or organizer (<c>Forbidden</c>).</response>
    [HttpGet("mine")]
    [Authorize(Policy = AuthorizationPolicies.AdminOrOrganizer)]
    [ProducesResponseType<PagedResponse<EventSummaryResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedResponse<EventSummaryResponse>>> Mine(
        [FromQuery] MyEventsQuery query, CancellationToken cancellationToken)
    {
        if (SessionClaims.GetCurrentUser(User) is not { } caller)
        {
            return Error(ErrorCode.Unauthorized);
        }

        var result = await eventService.ListMineAsync(caller, query, cancellationToken);
        return FromResult(result, page => Ok(page));
    }

    /// <summary>
    /// Gets an event with its venue. A draft is only returned to its organizer or an admin.
    /// </summary>
    /// <param name="id">Event id.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="200">The event.</response>
    /// <response code="404">No event with this id, or it's a draft the caller can't see (<c>EventNotFound</c>).</response>
    [HttpGet("{id:guid}")]
    [AllowAnonymous]
    [EdgeCache(EdgeCacheAttribute.EventSeconds)]
    [ProducesResponseType<EventResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<EventResponse>> GetById(Guid id, CancellationToken cancellationToken)
    {
        var result = await eventService.GetByIdAsync(id, SessionClaims.GetCurrentUser(User), cancellationToken);
        return FromResult(result, ev => Ok(ev));
    }

    /// <summary>
    /// Creates an event as a draft. The logged-in user becomes its organizer.
    /// </summary>
    /// <param name="request">Event data and the venue where it happens.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="201">Event created. The <c>Location</c> header points to it.</response>
    /// <response code="400">Invalid fields, such as a start date in the past (<c>InvalidParameters</c>), the venue doesn't exist (<c>InvalidVenue</c>), or the flyer isn't one the caller uploaded, wasn't sent, or is too large (<c>InvalidUpload</c>).</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    /// <response code="403">The logged-in user isn't an admin or organizer (<c>Forbidden</c>).</response>
    /// <response code="409">The flyer is already used by another event (<c>Conflict</c>).</response>
    /// <response code="502">The file storage couldn't check the flyer; try again (<c>FileStorageUnavailable</c>).</response>
    /// <response code="503">A flyer was sent and this server has no file storage configured (<c>FileStorageNotConfigured</c>).</response>
    [HttpPost]
    [Authorize(Policy = AuthorizationPolicies.AdminOrOrganizer)]
    [ProducesResponseType<EventResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status502BadGateway)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<EventResponse>> Create(
        [FromBody] CreateEventRequest request, CancellationToken cancellationToken)
    {
        if (SessionClaims.GetCurrentUser(User) is not { } caller)
        {
            return Error(ErrorCode.Unauthorized);
        }

        var result = await eventService.CreateAsync(caller, request, cancellationToken);
        return FromResult(result, ev => CreatedAtAction(nameof(GetById), new { id = ev.Id }, ev));
    }

    /// <summary>
    /// Replaces an event's data, including its venue and flyer. Works on draft and published events, not on cancelled ones.
    /// Send the current <c>flyerKey</c> to keep the flyer, a new one to replace it, or null to remove it; the old file is deleted.
    /// </summary>
    /// <param name="id">Event id.</param>
    /// <param name="request">New event data.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="200">The updated event.</response>
    /// <response code="400">Invalid fields (<c>InvalidParameters</c>), the venue doesn't exist (<c>InvalidVenue</c>), or the new flyer isn't one the caller uploaded, wasn't sent, or is too large (<c>InvalidUpload</c>).</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    /// <response code="403">Not an admin, or an organizer who didn't create the event (<c>Forbidden</c>).</response>
    /// <response code="404">No event with this id (<c>EventNotFound</c>).</response>
    /// <response code="409">The event is cancelled (<c>InvalidEventStatus</c>), the venue changed and the event already has tickets (<c>EventHasTickets</c>), or the flyer is already used by another event (<c>Conflict</c>).</response>
    /// <response code="502">The file storage couldn't check the new flyer; try again (<c>FileStorageUnavailable</c>).</response>
    /// <response code="503">A flyer was sent and this server has no file storage configured (<c>FileStorageNotConfigured</c>).</response>
    [HttpPut("{id:guid}")]
    [Authorize(Policy = AuthorizationPolicies.AdminOrOrganizer)]
    [ProducesResponseType<EventResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status502BadGateway)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<EventResponse>> Update(
        Guid id, [FromBody] UpdateEventRequest request, CancellationToken cancellationToken)
    {
        if (SessionClaims.GetCurrentUser(User) is not { } caller)
        {
            return Error(ErrorCode.Unauthorized);
        }

        var result = await eventService.UpdateAsync(id, caller, request, cancellationToken);
        return FromResult(result, ev => Ok(ev));
    }

    /// <summary>
    /// Deletes a draft event. The row is kept (soft delete) and its tickets are removed. A published event is cancelled instead.
    /// </summary>
    /// <param name="id">Event id.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="204">Event deleted.</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    /// <response code="403">Not an admin, or an organizer who didn't create the event (<c>Forbidden</c>).</response>
    /// <response code="404">No event with this id (<c>EventNotFound</c>).</response>
    /// <response code="409">The event isn't a draft (<c>InvalidEventStatus</c>).</response>
    [HttpDelete("{id:guid}")]
    [Authorize(Policy = AuthorizationPolicies.AdminOrOrganizer)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        if (SessionClaims.GetCurrentUser(User) is not { } caller)
        {
            return Error(ErrorCode.Unauthorized);
        }

        var result = await eventService.DeleteAsync(id, caller, cancellationToken);
        return FromResult(result, NoContent);
    }

    /// <summary>
    /// Publishes a draft event: it shows up in the public list and goes on sale.
    /// </summary>
    /// <param name="id">Event id.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="200">The published event.</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    /// <response code="403">Not an admin, or an organizer who didn't create the event (<c>Forbidden</c>).</response>
    /// <response code="404">No event with this id (<c>EventNotFound</c>).</response>
    /// <response code="409">The event isn't a draft (<c>InvalidEventStatus</c>), has already started (<c>EventAlreadyStarted</c>) or has no tickets (<c>EventHasNoTickets</c>).</response>
    [HttpPost("{id:guid}/publish")]
    [Authorize(Policy = AuthorizationPolicies.AdminOrOrganizer)]
    [ProducesResponseType<EventResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<EventResponse>> Publish(Guid id, CancellationToken cancellationToken)
    {
        if (SessionClaims.GetCurrentUser(User) is not { } caller)
        {
            return Error(ErrorCode.Unauthorized);
        }

        var result = await eventService.PublishAsync(id, caller, cancellationToken);
        return FromResult(result, ev => Ok(ev));
    }

    /// <summary>
    /// Cancels a draft or published event. It stops being sold and can't be published again.
    /// </summary>
    /// <param name="id">Event id.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="200">The cancelled event.</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    /// <response code="403">Not an admin, or an organizer who didn't create the event (<c>Forbidden</c>).</response>
    /// <response code="404">No event with this id (<c>EventNotFound</c>).</response>
    /// <response code="409">The event is already cancelled (<c>InvalidEventStatus</c>).</response>
    [HttpPost("{id:guid}/cancel")]
    [Authorize(Policy = AuthorizationPolicies.AdminOrOrganizer)]
    [ProducesResponseType<EventResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<EventResponse>> Cancel(Guid id, CancellationToken cancellationToken)
    {
        if (SessionClaims.GetCurrentUser(User) is not { } caller)
        {
            return Error(ErrorCode.Unauthorized);
        }

        var result = await eventService.CancelAsync(id, caller, cancellationToken);
        return FromResult(result, ev => Ok(ev));
    }
}
