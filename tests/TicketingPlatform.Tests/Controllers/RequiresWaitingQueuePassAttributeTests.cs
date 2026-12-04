using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Moq;
using ticketing_platform.Common;
using ticketing_platform.Common.Telemetry;
using ticketing_platform.Controllers;
using ticketing_platform.Controllers.Filters;
using ticketing_platform.DTOs;
using ticketing_platform.Services.WaitingQueue;
using TicketingPlatform.Tests.Common;

namespace TicketingPlatform.Tests.Controllers;

/// <summary>
/// The waiting queue pass filter: without a pass it answers 403 and never reaches the action; with one, or with the
/// queue off or Redis down (the queue answers true), the request goes on.
/// </summary>
public class RequiresWaitingQueuePassAttributeTests : IDisposable
{
    private static readonly Guid UserId = Guid.NewGuid();

    private readonly Mock<IWaitingQueue> _queue = new();
    private readonly TestMeterFactory _meterFactory = new();

    public void Dispose() => _meterFactory.Dispose();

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
        var filter = new WaitingQueuePassFilter(_queue.Object, new TicketingMetrics(_meterFactory));

        await filter.OnResourceExecutionAsync(context, () =>
        {
            reached = true;
            return Task.FromResult(new ResourceExecutedContext(context, []));
        });

        return (context, reached);
    }

    [Fact]
    public async Task Filter_Answers403_AndSkipsTheAction_WithoutAPass()
    {
        _queue.Setup(q => q.HasPassAsync(UserId)).ReturnsAsync(false);

        var (context, reached) = await RunAsync(Context());

        Assert.False(reached);
        var result = Assert.IsType<ObjectResult>(context.Result);
        Assert.Equal(StatusCodes.Status403Forbidden, result.StatusCode);
        Assert.Equal(ErrorCode.WaitingQueuePassRequired, Assert.IsType<ErrorResponse>(result.Value).Code);
    }

    [Fact]
    public async Task Filter_RunsTheAction_WithAPass()
    {
        _queue.Setup(q => q.HasPassAsync(UserId)).ReturnsAsync(true);

        var (context, reached) = await RunAsync(Context());

        Assert.True(reached);
        Assert.Null(context.Result);
    }

    [Fact]
    public async Task Filter_RunsTheAction_WithoutAsking_WhenNotLoggedIn()
    {
        var (_, reached) = await RunAsync(Context(loggedIn: false));

        Assert.True(reached);
        _queue.Verify(q => q.HasPassAsync(It.IsAny<Guid>()), Times.Never);
    }

    [Fact]
    public void Reserve_NeedsThePass_AfterTheRateLimit()
    {
        var reserve = typeof(BookingsController).GetMethod(nameof(BookingsController.Reserve))!;

        var pass = reserve.GetCustomAttribute<RequiresWaitingQueuePassAttribute>();
        var rateLimit = reserve.GetCustomAttribute<UserRateLimitAttribute>();

        Assert.NotNull(pass);
        Assert.NotNull(rateLimit);
        Assert.True(pass.Order > rateLimit.Order);
    }
}
