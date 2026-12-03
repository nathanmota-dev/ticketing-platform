using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ticketing_platform.Common;
using ticketing_platform.DTOs;
using ticketing_platform.Models;
using ticketing_platform.Services;
using ticketing_platform.Services.SeatChanges;
using ticketing_platform.Services.Security;

namespace ticketing_platform.Controllers;

/// <summary>
/// The seat changes of an event in real time, by Server-Sent Events. The client opens the stream, loads the seat map
/// when it gets <c>ready</c>, and applies every <c>seats</c> event on top; on <c>resync</c> or a reconnection, it loads
/// the map again.
/// </summary>
[Route("api/events/{eventId:guid}/tickets")]
[Tags("Tickets")]
public sealed class SeatStreamController(IEventService eventService, SeatChangeHub hub) : ApiControllerBase
{
    /// <summary>Time without any event before a <c>heartbeat</c>, under the 55 s idle timeout of Heroku's router.</summary>
    public static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Streams the seat changes of a published event (<c>text/event-stream</c>) until the client disconnects. Events:
    /// <c>ready</c> right after subscribing (load the seat map now), <c>seats</c> with the seats whose ticket was taken
    /// or freed, <c>resync</c> when changes may have been lost (load the map again) and <c>heartbeat</c> every 15 s
    /// without changes. General admission isn't streamed.
    /// </summary>
    /// <param name="eventId">Event id.</param>
    /// <param name="cancellationToken">Cancelled when the client disconnects.</param>
    /// <response code="200">The stream of seat changes.</response>
    /// <response code="404">No event with this id, or it's a draft the caller can't see (<c>EventNotFound</c>).</response>
    /// <response code="409">The event isn't published (<c>InvalidEventStatus</c>).</response>
    [HttpGet("stream")]
    [AllowAnonymous]
    [ProducesResponseType<SeatChange>(StatusCodes.Status200OK, "text/event-stream")]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Stream(Guid eventId, CancellationToken cancellationToken)
    {
        var result = await eventService.GetByIdAsync(eventId, SessionClaims.GetCurrentUser(User), cancellationToken);
        if (!result.IsSuccess)
        {
            return Error(result.Error!.Value);
        }

        if (result.Data!.Status != EventStatus.Published)
        {
            return Error(ErrorCode.InvalidEventStatus);
        }

        return new HttpResultActionResult(TypedResults.ServerSentEvents(ReadAsync(eventId, cancellationToken)));
    }

    private async IAsyncEnumerable<SseItem<object>> ReadAsync(
        Guid eventId, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // Subscribed before "ready", so nothing committed after the client loads the map is missed.
        using var subscription = hub.Subscribe(eventId);

        yield return new SseItem<object>(new { eventId }, SeatStreamEvents.Ready);

        await foreach (var item in subscription.ReadAllAsync(HeartbeatInterval, cancellationToken))
        {
            yield return new SseItem<object>(item.Data, item.Type);
        }
    }

    /// <summary>Runs a minimal API result (the SSE writer) from an MVC action.</summary>
    private sealed class HttpResultActionResult(IResult result) : IActionResult
    {
        public Task ExecuteResultAsync(ActionContext context) => result.ExecuteAsync(context.HttpContext);
    }
}
