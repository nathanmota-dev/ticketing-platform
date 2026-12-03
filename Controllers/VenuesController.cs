using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ticketing_platform.Common;
using ticketing_platform.Controllers.Filters;
using ticketing_platform.DTOs;
using ticketing_platform.Services;
using ticketing_platform.Services.Security;

namespace ticketing_platform.Controllers;

/// <summary>
/// Venues, their sections and seats. Anyone can read them. Admins and organizers create venues,
/// and an organizer only changes the venues they created.
/// </summary>
[Route("api/venues")]
[Tags("Venues")]
public sealed class VenuesController(IVenueService venueService) : ApiControllerBase
{
    /// <summary>
    /// Lists venues one page at a time, ordered by name. Doesn't include the sections.
    /// </summary>
    /// <param name="query">Search term, city and pagination.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="200">The requested page of venues.</response>
    /// <response code="400">Page or page size is out of range (<c>InvalidParameters</c>).</response>
    [HttpGet]
    [AllowAnonymous]
    [EdgeCache(EdgeCacheAttribute.VenueSeconds)]
    [ProducesResponseType<PagedResponse<VenueSummaryResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResponse<VenueSummaryResponse>>> List(
        [FromQuery] VenueQuery query, CancellationToken cancellationToken)
    {
        var result = await venueService.ListAsync(query, cancellationToken);
        return FromResult(result, page => Ok(page));
    }

    /// <summary>
    /// Gets a venue with its sections and the rows of each seated section.
    /// </summary>
    /// <param name="id">Venue id.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="200">The venue.</response>
    /// <response code="404">No venue with this id (<c>VenueNotFound</c>).</response>
    [HttpGet("{id:guid}")]
    [AllowAnonymous]
    [EdgeCache(EdgeCacheAttribute.VenueSeconds)]
    [ProducesResponseType<VenueResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<VenueResponse>> GetById(Guid id, CancellationToken cancellationToken)
    {
        var result = await venueService.GetByIdAsync(id, cancellationToken);
        return FromResult(result, venue => Ok(venue));
    }

    /// <summary>
    /// Creates a venue with its sections. The logged-in user becomes its owner.
    /// Seated sections get their seats generated from the rows.
    /// </summary>
    /// <param name="request">Venue data and at least one section.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="201">Venue created. The <c>Location</c> header points to it.</response>
    /// <response code="400">Invalid fields, such as a seated section without rows (<c>InvalidParameters</c>).</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    /// <response code="403">The logged-in user isn't an admin or organizer (<c>Forbidden</c>).</response>
    [HttpPost]
    [Authorize(Policy = AuthorizationPolicies.AdminOrOrganizer)]
    [ProducesResponseType<VenueResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<VenueResponse>> Create(
        [FromBody] CreateVenueRequest request, CancellationToken cancellationToken)
    {
        if (SessionClaims.GetCurrentUser(User) is not { } caller)
        {
            return Error(ErrorCode.Unauthorized);
        }

        var result = await venueService.CreateAsync(caller, request, cancellationToken);
        return FromResult(result, venue => CreatedAtAction(nameof(GetById), new { id = venue.Id }, venue));
    }

    /// <summary>
    /// Replaces a venue's name and address. Sections change through <c>/api/venues/{id}/sections</c>.
    /// </summary>
    /// <param name="id">Venue id.</param>
    /// <param name="request">New venue data.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="200">The updated venue.</response>
    /// <response code="400">Invalid fields (<c>InvalidParameters</c>).</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    /// <response code="403">Not an admin, or an organizer who didn't create the venue (<c>Forbidden</c>).</response>
    /// <response code="404">No venue with this id (<c>VenueNotFound</c>).</response>
    [HttpPut("{id:guid}")]
    [Authorize(Policy = AuthorizationPolicies.AdminOrOrganizer)]
    [ProducesResponseType<VenueResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<VenueResponse>> Update(
        Guid id, [FromBody] UpdateVenueRequest request, CancellationToken cancellationToken)
    {
        if (SessionClaims.GetCurrentUser(User) is not { } caller)
        {
            return Error(ErrorCode.Unauthorized);
        }

        var result = await venueService.UpdateAsync(id, caller, request, cancellationToken);
        return FromResult(result, venue => Ok(venue));
    }

    /// <summary>
    /// Deletes a venue. The row is kept (soft delete) and its sections, seats and past events stop being returned.
    /// A venue with upcoming events can't be deleted.
    /// </summary>
    /// <param name="id">Venue id.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="204">Venue deleted.</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    /// <response code="403">Not an admin, or an organizer who didn't create the venue (<c>Forbidden</c>).</response>
    /// <response code="404">No venue with this id (<c>VenueNotFound</c>).</response>
    /// <response code="409">The venue has events that haven't started and aren't cancelled (<c>VenueHasUpcomingEvents</c>).</response>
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

        var result = await venueService.DeleteAsync(id, caller, cancellationToken);
        return FromResult(result, NoContent);
    }

    /// <summary>
    /// Adds a section to a venue. A seated section gets its seats generated from the rows.
    /// </summary>
    /// <param name="id">Venue id.</param>
    /// <param name="request">The section.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="201">Section created. It's returned by <c>GET /api/venues/{id}</c>, so there's no <c>Location</c>.</response>
    /// <response code="400">Invalid fields (<c>InvalidParameters</c>).</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    /// <response code="403">Not an admin, or an organizer who didn't create the venue (<c>Forbidden</c>).</response>
    /// <response code="404">No venue with this id (<c>VenueNotFound</c>).</response>
    /// <response code="409">Another section of the venue has this name (<c>SectionNameInUse</c>).</response>
    [HttpPost("{id:guid}/sections")]
    [Authorize(Policy = AuthorizationPolicies.AdminOrOrganizer)]
    [ProducesResponseType<VenueSectionResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<VenueSectionResponse>> AddSection(
        Guid id, [FromBody] VenueSectionRequest request, CancellationToken cancellationToken)
    {
        if (SessionClaims.GetCurrentUser(User) is not { } caller)
        {
            return Error(ErrorCode.Unauthorized);
        }

        var result = await venueService.AddSectionAsync(id, caller, request, cancellationToken);
        return FromResult(result, section => StatusCode(StatusCodes.Status201Created, section));
    }

    /// <summary>
    /// Replaces a section's name, type and capacity or rows. The section keeps its id and its seats are recreated.
    /// </summary>
    /// <param name="id">Venue id.</param>
    /// <param name="sectionId">Section id.</param>
    /// <param name="request">The new section data.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="200">The updated section.</response>
    /// <response code="400">Invalid fields (<c>InvalidParameters</c>).</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    /// <response code="403">Not an admin, or an organizer who didn't create the venue (<c>Forbidden</c>).</response>
    /// <response code="404">No venue (<c>VenueNotFound</c>) or section (<c>VenueSectionNotFound</c>) with this id.</response>
    /// <response code="409">Another section of the venue has this name (<c>SectionNameInUse</c>), or the section has tickets (<c>SectionHasTickets</c>).</response>
    [HttpPut("{id:guid}/sections/{sectionId:guid}")]
    [Authorize(Policy = AuthorizationPolicies.AdminOrOrganizer)]
    [ProducesResponseType<VenueSectionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<VenueSectionResponse>> UpdateSection(
        Guid id, Guid sectionId, [FromBody] VenueSectionRequest request, CancellationToken cancellationToken)
    {
        if (SessionClaims.GetCurrentUser(User) is not { } caller)
        {
            return Error(ErrorCode.Unauthorized);
        }

        var result = await venueService.UpdateSectionAsync(id, sectionId, caller, request, cancellationToken);
        return FromResult(result, section => Ok(section));
    }

    /// <summary>
    /// Deletes a section and its seats. A venue keeps at least one section.
    /// </summary>
    /// <param name="id">Venue id.</param>
    /// <param name="sectionId">Section id.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="204">Section deleted.</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    /// <response code="403">Not an admin, or an organizer who didn't create the venue (<c>Forbidden</c>).</response>
    /// <response code="404">No venue (<c>VenueNotFound</c>) or section (<c>VenueSectionNotFound</c>) with this id.</response>
    /// <response code="409">It's the venue's only section (<c>LastVenueSection</c>), or the section has tickets (<c>SectionHasTickets</c>).</response>
    [HttpDelete("{id:guid}/sections/{sectionId:guid}")]
    [Authorize(Policy = AuthorizationPolicies.AdminOrOrganizer)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DeleteSection(Guid id, Guid sectionId, CancellationToken cancellationToken)
    {
        if (SessionClaims.GetCurrentUser(User) is not { } caller)
        {
            return Error(ErrorCode.Unauthorized);
        }

        var result = await venueService.DeleteSectionAsync(id, sectionId, caller, cancellationToken);
        return FromResult(result, NoContent);
    }
}
