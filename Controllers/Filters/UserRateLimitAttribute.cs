using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using ticketing_platform.Common;
using ticketing_platform.DTOs;
using ticketing_platform.Services.RateLimiting;
using ticketing_platform.Services.Security;

namespace ticketing_platform.Controllers.Filters;

/// <summary>
/// Limits how often the logged-in user calls the action, by a policy (see
/// <see cref="RateLimitSettings"/>). Over the limit, it answers <c>429 TooManyRequests</c> with a <c>Retry-After</c>
/// header. It runs after authorization and before model binding, so a refused request costs no body parsing and no
/// database call. The action documents the 429 like any other status.
/// </summary>
public sealed class UserRateLimitAttribute : TypeFilterAttribute
{
    public UserRateLimitAttribute(string policy) : base(typeof(UserRateLimitFilter))
    {
        Policy = policy;
        Arguments = [policy];
    }

    /// <summary>The policy in <see cref="RateLimitPolicies"/>.</summary>
    public string Policy { get; }
}

/// <summary>The filter behind <see cref="UserRateLimitAttribute"/>.</summary>
public sealed class UserRateLimitFilter(string policy, IUserRateLimiter rateLimiter) : IAsyncResourceFilter
{
    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        // Anonymous callers never get here on a logged-in route; on any other route the IP limit (load balancer) applies.
        if (SessionClaims.GetUserId(context.HttpContext.User) is not { } userId)
        {
            await next();
            return;
        }

        var result = await rateLimiter.TryAcquireAsync(policy, userId);
        if (result.Outcome == RateLimitOutcome.Limited)
        {
            var seconds = Math.Max(1, (int)Math.Ceiling(result.RetryAfter.TotalSeconds));
            context.HttpContext.Response.Headers.RetryAfter = seconds.ToString();
            context.Result = new ObjectResult(ErrorResponse.From(ErrorCode.TooManyRequests))
            {
                StatusCode = ErrorCatalog.Get(ErrorCode.TooManyRequests).StatusCode
            };
            return;
        }

        await next();
    }
}
