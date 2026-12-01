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
/// HTTP responses. Business rules are covered in TicketServiceTests.
/// </summary>
public class TicketsControllerTests
{
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly Guid EventId = Guid.NewGuid();

    private readonly Mock<ITicketService> _service = new();
    private readonly TicketsController _controller;

    public TicketsControllerTests()
    {
        _controller = new TicketsController(_service.Object);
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

    private static GenerateTicketsRequest Request() => new()
    {
        Sections = [new TicketBatchRequest { SectionId = Guid.NewGuid(), Price = 200m }]
    };

    private static EventTicketsResponse Availability() => new() { EventId = EventId, Sections = [] };

    private static void AssertError(IActionResult? result, ErrorCode code, int expectedStatus)
    {
        var error = Assert.IsType<ObjectResult>(result);
        Assert.Equal(expectedStatus, error.StatusCode);
        Assert.Equal(code, Assert.IsType<ErrorResponse>(error.Value).Code);
    }

    // ---- Generate ----

    [Fact]
    public async Task Generate_Returns201_PointingToTheAvailability()
    {
        IReadOnlyList<TicketBatchResponse> batches = [];
        _service
            .Setup(s => s.GenerateAsync(EventId, new CurrentUser(UserId, false), It.IsAny<GenerateTicketsRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<IReadOnlyList<TicketBatchResponse>>.Success(batches));

        var response = await _controller.Generate(EventId, Request(), CancellationToken.None);

        var created = Assert.IsType<CreatedAtActionResult>(response.Result);
        Assert.Equal(nameof(TicketsController.GetAvailability), created.ActionName);
        Assert.Equal(EventId, created.RouteValues!["eventId"]);
        Assert.Same(batches, created.Value);
    }

    [Theory]
    [InlineData(ErrorCode.InvalidSection, StatusCodes.Status400BadRequest)]
    [InlineData(ErrorCode.InvalidTicketBatch, StatusCodes.Status400BadRequest)]
    [InlineData(ErrorCode.Forbidden, StatusCodes.Status403Forbidden)]
    [InlineData(ErrorCode.EventNotFound, StatusCodes.Status404NotFound)]
    [InlineData(ErrorCode.SectionCapacityExceeded, StatusCodes.Status409Conflict)]
    [InlineData(ErrorCode.EventAlreadyStarted, StatusCodes.Status409Conflict)]
    public async Task Generate_MapsServiceErrors(ErrorCode code, int expectedStatus)
    {
        _service
            .Setup(s => s.GenerateAsync(EventId, It.IsAny<CurrentUser>(), It.IsAny<GenerateTicketsRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<IReadOnlyList<TicketBatchResponse>>.Failure(code));

        var response = await _controller.Generate(EventId, Request(), CancellationToken.None);

        AssertError(response.Result, code, expectedStatus);
    }

    [Fact]
    public async Task Generate_Returns401_WhenTheUserIdClaimIsMissing()
    {
        LogOut();

        var response = await _controller.Generate(EventId, Request(), CancellationToken.None);

        AssertError(response.Result, ErrorCode.Unauthorized, StatusCodes.Status401Unauthorized);
        _service.VerifyNoOtherCalls();
    }

    // ---- GetAvailability ----

    [Fact]
    public async Task GetAvailability_PassesANullCaller_WhenAnonymous()
    {
        LogOut();
        var availability = Availability();
        _service
            .Setup(s => s.GetAvailabilityAsync(EventId, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<EventTicketsResponse>.Success(availability));

        var response = await _controller.GetAvailability(EventId, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(response.Result);
        Assert.Same(availability, ok.Value);
    }

    [Fact]
    public async Task GetAvailability_PassesTheCaller_WhenLoggedIn()
    {
        LogInAs(Role.Names.Admin);
        _service
            .Setup(s => s.GetAvailabilityAsync(EventId, new CurrentUser(UserId, true), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<EventTicketsResponse>.Success(Availability()));

        var response = await _controller.GetAvailability(EventId, CancellationToken.None);

        Assert.IsType<OkObjectResult>(response.Result);
    }

    [Fact]
    public async Task GetAvailability_Returns404_WhenTheEventIsNotFound()
    {
        _service
            .Setup(s => s.GetAvailabilityAsync(EventId, It.IsAny<CurrentUser?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<EventTicketsResponse>.Failure(ErrorCode.EventNotFound));

        var response = await _controller.GetAvailability(EventId, CancellationToken.None);

        AssertError(response.Result, ErrorCode.EventNotFound, StatusCodes.Status404NotFound);
    }

    // ---- GetSectionSeats ----

    [Fact]
    public async Task GetSectionSeats_Returns200_WithTheSection()
    {
        LogOut();
        var sectionId = Guid.NewGuid();
        var seats = new SectionSeatsResponse
        {
            EventId = EventId,
            Section = new SectionTicketsResponse
            {
                SectionId = sectionId,
                Name = "Cadeira A",
                Type = VenueSectionType.Seated,
                Capacity = 10,
                TicketCount = 0,
                CurrentBatch = null,
                Batches = []
            },
            Seats = []
        };
        _service
            .Setup(s => s.GetSectionSeatsAsync(EventId, sectionId, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<SectionSeatsResponse>.Success(seats));

        var response = await _controller.GetSectionSeats(EventId, sectionId, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(response.Result);
        Assert.Same(seats, ok.Value);
    }

    [Fact]
    public async Task GetSectionSeats_Returns404_WhenTheSectionIsNotFound()
    {
        _service
            .Setup(s => s.GetSectionSeatsAsync(EventId, It.IsAny<Guid>(), It.IsAny<CurrentUser?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<SectionSeatsResponse>.Failure(ErrorCode.VenueSectionNotFound));

        var response = await _controller.GetSectionSeats(EventId, Guid.NewGuid(), CancellationToken.None);

        AssertError(response.Result, ErrorCode.VenueSectionNotFound, StatusCodes.Status404NotFound);
    }
}
