using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Moq;
using ticketing_platform.Common;
using ticketing_platform.Controllers;
using ticketing_platform.Controllers.Filters;
using ticketing_platform.DTOs;
using ticketing_platform.Services.RateLimiting;

namespace TicketingPlatform.Tests.Controllers;

/// <summary>
/// The per-user rate limit filter: over the limit it answers 429 with Retry-After and never reaches the action;
/// within the limit, or with Redis down (fail open), the request goes on.
/// </summary>
public class UserRateLimitAttributeTests
{
    private static readonly Guid UserId = Guid.NewGuid();

    private readonly Mock<IUserRateLimiter> _limiter = new();

    private static ResourceExecutingContext Context(bool loggedIn = true)
    {
        var identity = loggedIn
            ? new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, UserId.ToString())], "test")
            : new ClaimsIdentity();
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(identity) };
        var action = new ActionContext(http, new RouteData(), new ActionDescriptor());
        return new ResourceExecutingContext(action, [], []);
    }

    private async Task<(ResourceExecutingContext Context, bool Reached)> RunAsync(ResourceExecutingContext context)
    {
        var reached = false;
        var filter = new UserRateLimitFilter(RateLimitPolicies.Reserve, _limiter.Object);

        await filter.OnResourceExecutionAsync(context, () =>
        {
            reached = true;
            return Task.FromResult(new ResourceExecutedContext(context, []));
        });

        return (context, reached);
    }

    [Fact]
    public async Task Filter_Answers429WithRetryAfter_AndSkipsTheAction_WhenLimited()
    {
        _limiter.Setup(l => l.TryAcquireAsync(RateLimitPolicies.Reserve, UserId))
            .ReturnsAsync(RateLimitResult.Limited(TimeSpan.FromSeconds(41.2)));

        var (context, reached) = await RunAsync(Context());

        Assert.False(reached);
        var result = Assert.IsType<ObjectResult>(context.Result);
        Assert.Equal(StatusCodes.Status429TooManyRequests, result.StatusCode);
        Assert.Equal(ErrorCode.TooManyRequests, Assert.IsType<ErrorResponse>(result.Value).Code);
        Assert.Equal("42", context.HttpContext.Response.Headers.RetryAfter.ToString());
    }

    [Theory]
    [InlineData(RateLimitOutcome.Allowed)]
    [InlineData(RateLimitOutcome.Unavailable)]
    public async Task Filter_RunsTheAction_WhenAllowedOrRedisIsDown(RateLimitOutcome outcome)
    {
        _limiter.Setup(l => l.TryAcquireAsync(RateLimitPolicies.Reserve, UserId))
            .ReturnsAsync(new RateLimitResult(outcome, TimeSpan.Zero));

        var (context, reached) = await RunAsync(Context());

        Assert.True(reached);
        Assert.Null(context.Result);
    }

    [Fact]
    public async Task Filter_RunsTheAction_WithoutCounting_WhenNotLoggedIn()
    {
        var (_, reached) = await RunAsync(Context(loggedIn: false));

        Assert.True(reached);
        _limiter.Verify(l => l.TryAcquireAsync(It.IsAny<string>(), It.IsAny<Guid>()), Times.Never);
    }

    [Fact]
    public void Reserve_HasTheReserveRateLimit()
    {
        var attribute = typeof(BookingsController)
            .GetMethod(nameof(BookingsController.Reserve))!
            .GetCustomAttribute<UserRateLimitAttribute>();

        Assert.NotNull(attribute);
        Assert.Equal(RateLimitPolicies.Reserve, attribute.Policy);
    }
}
