using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using ticketing_platform.Common;
using ticketing_platform.Controllers;
using ticketing_platform.DTOs;
using ticketing_platform.Models;
using ticketing_platform.Services;
using ticketing_platform.Services.Security;

namespace TicketingPlatform.Tests.Controllers;

/// <summary>
/// Checks that the controller passes the caller to the service and turns results into the right
/// HTTP responses. Business rules are covered in EventServiceTests.
/// </summary>
public class EventsControllerTests
{
    private static readonly Guid UserId = Guid.NewGuid();

    private readonly Mock<IEventService> _service = new();
    private readonly EventsController _controller;

    public EventsControllerTests()
    {
        _controller = new EventsController(_service.Object);
        LogInAs(Role.Names.Organizer);
    }

    private void LogInAs(params string[] roles)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, UserId.ToString()) };
        claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r)));

        _controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) }
        };
    }

    private void LogOut() => _controller.ControllerContext.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity());

    private static EventResponse SampleEvent(EventStatus status = EventStatus.Draft) => new()
    {
        Id = Guid.NewGuid(),
        Name = "Coldplay",
        Description = null,
        Category = "show",
        StartsAt = DateTime.UtcNow.AddDays(30),
        EndsAt = null,
        Status = status,
        OrganizerId = UserId,
        Venue = new EventVenueResponse
        {
            Id = Guid.NewGuid(),
            Name = "Allianz Parque",
            City = "São Paulo",
            State = "SP",
            Country = "BR"
        },
        FlyerKey = null,
        FlyerUrl = null,
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow
    };

    private static void AssertError(IActionResult? result, ErrorCode code, int expectedStatus)
    {
        var error = Assert.IsType<ObjectResult>(result);
        Assert.Equal(expectedStatus, error.StatusCode);
        Assert.Equal(code, Assert.IsType<ErrorResponse>(error.Value).Code);
    }

    // ---- List ----

    [Fact]
    public async Task List_Returns200_WithThePage()
    {
        var page = new PagedResponse<EventSummaryResponse> { Items = [], Page = 1, PageSize = 20, Total = 0 };
        _service
            .Setup(s => s.ListAsync(It.IsAny<EventQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<PagedResponse<EventSummaryResponse>>.Success(page));

        var response = await _controller.List(new EventQuery(), CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(response.Result);
        Assert.Same(page, ok.Value);
    }

    // ---- Mine ----

    [Fact]
    public async Task Mine_Returns200_AndPassesTheCaller()
    {
        var page = new PagedResponse<EventSummaryResponse> { Items = [], Page = 1, PageSize = 20, Total = 0 };
        _service
            .Setup(s => s.ListMineAsync(It.IsAny<CurrentUser>(), It.IsAny<MyEventsQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<PagedResponse<EventSummaryResponse>>.Success(page));

        var response = await _controller.Mine(new MyEventsQuery(), CancellationToken.None);

        Assert.IsType<OkObjectResult>(response.Result);
        _service.Verify(s => s.ListMineAsync(new CurrentUser(UserId, false), It.IsAny<MyEventsQuery>(), It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task Mine_Returns401_WhenTheUserIdClaimIsMissing()
    {
        LogOut();

        var response = await _controller.Mine(new MyEventsQuery(), CancellationToken.None);

        AssertError(response.Result, ErrorCode.Unauthorized, StatusCodes.Status401Unauthorized);
        _service.VerifyNoOtherCalls();
    }

    // ---- GetById ----

    [Fact]
    public async Task GetById_PassesANullCaller_WhenAnonymous()
    {
        LogOut();
        var ev = SampleEvent(EventStatus.Published);
        _service
            .Setup(s => s.GetByIdAsync(ev.Id, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<EventResponse>.Success(ev));

        var response = await _controller.GetById(ev.Id, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(response.Result);
        Assert.Same(ev, ok.Value);
    }

    [Fact]
    public async Task GetById_PassesTheCaller_WhenLoggedIn()
    {
        LogInAs(Role.Names.Admin);
        var ev = SampleEvent();
        _service
            .Setup(s => s.GetByIdAsync(ev.Id, new CurrentUser(UserId, true), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<EventResponse>.Success(ev));

        var response = await _controller.GetById(ev.Id, CancellationToken.None);

        Assert.IsType<OkObjectResult>(response.Result);
    }

    [Fact]
    public async Task GetById_Returns404_WhenEventNotFound()
    {
        _service
            .Setup(s => s.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CurrentUser?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<EventResponse>.Failure(ErrorCode.EventNotFound));

        var response = await _controller.GetById(Guid.NewGuid(), CancellationToken.None);

        AssertError(response.Result, ErrorCode.EventNotFound, StatusCodes.Status404NotFound);
    }

    // ---- Create ----

    [Fact]
    public async Task Create_Returns201_PointingToGetById()
    {
        var ev = SampleEvent();
        _service
            .Setup(s => s.CreateAsync(It.IsAny<CurrentUser>(), It.IsAny<CreateEventRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<EventResponse>.Success(ev));

        var response = await _controller.Create(new CreateEventRequest(), CancellationToken.None);

        var created = Assert.IsType<CreatedAtActionResult>(response.Result);
        Assert.Equal(nameof(EventsController.GetById), created.ActionName);
        Assert.Equal(ev.Id, created.RouteValues!["id"]);
        Assert.Same(ev, created.Value);
    }

    [Fact]
    public async Task Create_Returns400_WhenTheVenueDoesNotExist()
    {
        _service
            .Setup(s => s.CreateAsync(It.IsAny<CurrentUser>(), It.IsAny<CreateEventRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<EventResponse>.Failure(ErrorCode.InvalidVenue));

        var response = await _controller.Create(new CreateEventRequest(), CancellationToken.None);

        AssertError(response.Result, ErrorCode.InvalidVenue, StatusCodes.Status400BadRequest);
    }

    [Fact]
    public async Task Create_Returns401_WhenTheUserIdClaimIsMissing()
    {
        LogOut();

        var response = await _controller.Create(new CreateEventRequest(), CancellationToken.None);

        AssertError(response.Result, ErrorCode.Unauthorized, StatusCodes.Status401Unauthorized);
        _service.VerifyNoOtherCalls();
    }

    // ---- Update ----

    [Theory]
    [InlineData(ErrorCode.Forbidden, StatusCodes.Status403Forbidden)]
    [InlineData(ErrorCode.EventNotFound, StatusCodes.Status404NotFound)]
    [InlineData(ErrorCode.InvalidEventStatus, StatusCodes.Status409Conflict)]
    public async Task Update_ReturnsCatalogStatusAndErrorBody_OnFailure(ErrorCode code, int expectedStatus)
    {
        _service
            .Setup(s => s.UpdateAsync(It.IsAny<Guid>(), It.IsAny<CurrentUser>(), It.IsAny<UpdateEventRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<EventResponse>.Failure(code));

        var response = await _controller.Update(Guid.NewGuid(), new UpdateEventRequest(), CancellationToken.None);

        AssertError(response.Result, code, expectedStatus);
    }

    // ---- Delete ----

    [Fact]
    public async Task Delete_Returns204_OnSuccess()
    {
        _service
            .Setup(s => s.DeleteAsync(It.IsAny<Guid>(), It.IsAny<CurrentUser>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult.Success());

        var response = await _controller.Delete(Guid.NewGuid(), CancellationToken.None);

        Assert.IsType<NoContentResult>(response);
    }

    [Fact]
    public async Task Delete_Returns409_WhenTheEventIsNotADraft()
    {
        _service
            .Setup(s => s.DeleteAsync(It.IsAny<Guid>(), It.IsAny<CurrentUser>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult.Failure(ErrorCode.InvalidEventStatus));

        var response = await _controller.Delete(Guid.NewGuid(), CancellationToken.None);

        AssertError(response, ErrorCode.InvalidEventStatus, StatusCodes.Status409Conflict);
    }

    // ---- Publish ----

    [Fact]
    public async Task Publish_Returns200_WithTheEvent()
    {
        var ev = SampleEvent(EventStatus.Published);
        _service
            .Setup(s => s.PublishAsync(ev.Id, It.IsAny<CurrentUser>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<EventResponse>.Success(ev));

        var response = await _controller.Publish(ev.Id, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(response.Result);
        Assert.Same(ev, ok.Value);
    }

    [Fact]
    public async Task Publish_Returns409_WhenTheEventAlreadyStarted()
    {
        _service
            .Setup(s => s.PublishAsync(It.IsAny<Guid>(), It.IsAny<CurrentUser>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<EventResponse>.Failure(ErrorCode.EventAlreadyStarted));

        var response = await _controller.Publish(Guid.NewGuid(), CancellationToken.None);

        AssertError(response.Result, ErrorCode.EventAlreadyStarted, StatusCodes.Status409Conflict);
    }

    // ---- Cancel ----

    [Fact]
    public async Task Cancel_Returns200_WithTheEvent()
    {
        var ev = SampleEvent(EventStatus.Cancelled);
        _service
            .Setup(s => s.CancelAsync(ev.Id, It.IsAny<CurrentUser>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<EventResponse>.Success(ev));

        var response = await _controller.Cancel(ev.Id, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(response.Result);
        Assert.Same(ev, ok.Value);
    }

    [Fact]
    public async Task Cancel_Returns401_WhenTheUserIdClaimIsMissing()
    {
        LogOut();

        var response = await _controller.Cancel(Guid.NewGuid(), CancellationToken.None);

        AssertError(response.Result, ErrorCode.Unauthorized, StatusCodes.Status401Unauthorized);
        _service.VerifyNoOtherCalls();
    }
}
