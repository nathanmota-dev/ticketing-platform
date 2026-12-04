using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using ticketing_platform.Common;
using ticketing_platform.Common.Telemetry;
using ticketing_platform.DTOs;
using ticketing_platform.Services.Security;
using ticketing_platform.Services.WaitingQueue;

namespace ticketing_platform.Controllers.Filters;

/// <summary>
/// Lets the action run only for a user holding a pass of the waiting queue (<see cref="IWaitingQueue"/>); without one
/// it answers <c>403 WaitingQueuePassRequired</c>. It runs before model binding and after <c>[UserRateLimit]</c>
/// (<see cref="FilterOrder"/>), so a refused request costs no body parsing and no database call. With
/// <c>Features:WaitingQueue</c> off or Redis down, everyone passes (fail open). The action documents the 403.
/// </summary>
public sealed class RequiresWaitingQueuePassAttribute : TypeFilterAttribute
{
    /// <summary>After the rate limit (order 0): a user over the limit is refused without asking the queue.</summary>
    public const int FilterOrder = 1;

    public RequiresWaitingQueuePassAttribute() : base(typeof(WaitingQueuePassFilter))
    {
        Order = FilterOrder;
    }
}

/// <summary>The filter behind <see cref="RequiresWaitingQueuePassAttribute"/>.</summary>
public sealed class WaitingQueuePassFilter(IWaitingQueue queue, TicketingMetrics metrics) : IAsyncResourceFilter
{
    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        // Anonymous callers never get here on a logged-in route.
        if (SessionClaims.GetUserId(context.HttpContext.User) is not { } userId || await queue.HasPassAsync(userId))
        {
            await next();
            return;
        }

        metrics.WaitingQueuePassRequired();
        context.Result = new ObjectResult(ErrorResponse.From(ErrorCode.WaitingQueuePassRequired))
        {
            StatusCode = ErrorCatalog.Get(ErrorCode.WaitingQueuePassRequired).StatusCode
        };
    }
}
