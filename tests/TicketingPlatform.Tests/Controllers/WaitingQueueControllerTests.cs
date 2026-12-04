using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Moq;
using ticketing_platform.Common;
using ticketing_platform.Controllers;
using ticketing_platform.Controllers.Filters;
using ticketing_platform.DTOs;
using ticketing_platform.Services.RateLimiting;
using ticketing_platform.Services.WaitingQueue;

namespace TicketingPlatform.Tests.Controllers;

/// <summary>The HTTP mapping of the waiting queue routes. The rules are in WaitingQueueServiceTests.</summary>
public class WaitingQueueControllerTests
{
    private static readonly Guid UserId = Guid.NewGuid();

    private readonly Mock<IWaitingQueueService> _service = new();
    private readonly WaitingQueueController _controller;

    public WaitingQueueControllerTests()
    {
        _controller = new WaitingQueueController(_service.Object)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, UserId.ToString())], "test"))
                }
            }
        };
    }

    private void LogOut() => _controller.ControllerContext.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity());

    private static readonly WaitingQueueStatusResponse Waiting = new()
    {
        Status = WaitingQueueStatus.Waiting,
        Position = 12,
        AheadOfYou = 11,
        WaitingCount = 40,
        PassExpiresAt = null,
        PollAfterSeconds = 5
    };

    private static int? StatusOf(IActionResult result) => (result as IStatusCodeActionResult)?.StatusCode;

    private static ErrorCode? CodeOf(IActionResult result) => ((result as ObjectResult)?.Value as ErrorResponse)?.Code;

    // ---- Join ----

    [Fact]
    public async Task Join_Returns200WithThePlace()
    {
        _service.Setup(s => s.EnterAsync(UserId)).ReturnsAsync(ServiceResult<WaitingQueueStatusResponse>.Success(Waiting));

        var result = await _controller.Join();

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        Assert.Same(Waiting, ok.Value);
    }

    [Fact]
    public async Task Join_Returns401_WhenNotLoggedIn()
    {
        LogOut();

        var result = await _controller.Join();

        Assert.Equal(StatusCodes.Status401Unauthorized, StatusOf(result.Result!));
        Assert.Equal(ErrorCode.Unauthorized, CodeOf(result.Result!));
        _service.Verify(s => s.EnterAsync(It.IsAny<Guid>()), Times.Never);
    }

    [Fact]
    public void Join_HasTheJoinQueueRateLimit()
    {
        var attribute = typeof(WaitingQueueController)
            .GetMethod(nameof(WaitingQueueController.Join))!
            .GetCustomAttribute<UserRateLimitAttribute>();

        Assert.NotNull(attribute);
        Assert.Equal(RateLimitPolicies.JoinQueue, attribute.Policy);
    }

    // ---- GetMine ----

    [Fact]
    public async Task GetMine_Returns200WithThePlace()
    {
        _service.Setup(s => s.GetStatusAsync(UserId)).ReturnsAsync(ServiceResult<WaitingQueueStatusResponse>.Success(Waiting));

        var result = await _controller.GetMine();

        Assert.Same(Waiting, Assert.IsType<OkObjectResult>(result.Result).Value);
    }

    [Fact]
    public async Task GetMine_Returns404_WhenNotInTheQueue()
    {
        _service.Setup(s => s.GetStatusAsync(UserId))
            .ReturnsAsync(ServiceResult<WaitingQueueStatusResponse>.Failure(ErrorCode.NotInWaitingQueue));

        var result = await _controller.GetMine();

        Assert.Equal(StatusCodes.Status404NotFound, StatusOf(result.Result!));
        Assert.Equal(ErrorCode.NotInWaitingQueue, CodeOf(result.Result!));
    }

    [Fact]
    public async Task GetMine_Returns401_WhenNotLoggedIn()
    {
        LogOut();

        var result = await _controller.GetMine();

        Assert.Equal(StatusCodes.Status401Unauthorized, StatusOf(result.Result!));
    }

    // ---- Leave ----

    [Fact]
    public async Task Leave_Returns204()
    {
        _service.Setup(s => s.LeaveAsync(UserId)).ReturnsAsync(ServiceResult.Success());

        var result = await _controller.Leave();

        Assert.IsType<NoContentResult>(result);
        _service.Verify(s => s.LeaveAsync(UserId), Times.Once);
    }

    [Fact]
    public async Task Leave_Returns401_WhenNotLoggedIn()
    {
        LogOut();

        var result = await _controller.Leave();

        Assert.Equal(StatusCodes.Status401Unauthorized, StatusOf(result));
        _service.Verify(s => s.LeaveAsync(It.IsAny<Guid>()), Times.Never);
    }
}
