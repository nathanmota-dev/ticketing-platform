using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ticketing_platform.Common;
using ticketing_platform.Controllers.Filters;
using ticketing_platform.DTOs;
using ticketing_platform.Services.RateLimiting;
using ticketing_platform.Services.Security;
using ticketing_platform.Services.WaitingQueue;

namespace ticketing_platform.Controllers;

/// <summary>
/// The virtual waiting queue in front of the reserve: at most N users reserve at once, for the whole platform. Join,
/// poll the place until admitted, then reserve with the pass (<c>POST /api/bookings</c>). While there's room, joining
/// admits at once. See <c>Docs/fila-virtual.md</c>.
/// </summary>
[Route("api/waiting-queue")]
[Tags("Waiting queue")]
[Authorize]
public sealed class WaitingQueueController(IWaitingQueueService waitingQueueService) : ApiControllerBase
{
    /// <summary>
    /// Joins the waiting queue, or admits the caller at once when fewer than N users hold a pass. Joining again keeps
    /// the place. While waiting, poll <c>GET /api/waiting-queue/me</c> every <c>pollAfterSeconds</c>. Limited per user
    /// (<c>RateLimiting:JoinQueue</c>, 10 a minute by default).
    /// </summary>
    /// <response code="200">Admitted (with the pass's end) or waiting (with the place in line).</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    /// <response code="429">Too many joins by this user; try again after the <c>Retry-After</c> seconds (<c>TooManyRequests</c>).</response>
    [HttpPost]
    [UserRateLimit(RateLimitPolicies.JoinQueue)]
    [ProducesResponseType<WaitingQueueStatusResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<WaitingQueueStatusResponse>> Join()
    {
        if (SessionClaims.GetUserId(User) is not { } userId)
        {
            return Error(ErrorCode.Unauthorized);
        }

        var result = await waitingQueueService.EnterAsync(userId);
        return FromResult(result, status => Ok(status));
    }

    /// <summary>
    /// Gets the caller's place in the waiting queue. Polling keeps the place (a user who stops polling loses it) and
    /// admits the next users when passes end.
    /// </summary>
    /// <response code="200">Admitted (with the pass's end) or waiting (with the place in line).</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    /// <response code="404">Not in the queue: never joined, left, or lost the place for not polling (<c>NotInWaitingQueue</c>).</response>
    [HttpGet("me")]
    [ProducesResponseType<WaitingQueueStatusResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<WaitingQueueStatusResponse>> GetMine()
    {
        if (SessionClaims.GetUserId(User) is not { } userId)
        {
            return Error(ErrorCode.Unauthorized);
        }

        var result = await waitingQueueService.GetStatusAsync(userId);
        return FromResult(result, status => Ok(status));
    }

    /// <summary>
    /// Leaves the waiting queue, or gives back the pass, so the next user in line is admitted. A booking already
    /// reserved keeps its tickets.
    /// </summary>
    /// <response code="204">Out of the queue (also when the caller wasn't in it).</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    [HttpDelete("me")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult> Leave()
    {
        if (SessionClaims.GetUserId(User) is not { } userId)
        {
            return Error(ErrorCode.Unauthorized);
        }

        var result = await waitingQueueService.LeaveAsync(userId);
        return FromResult(result, NoContent);
    }
}
