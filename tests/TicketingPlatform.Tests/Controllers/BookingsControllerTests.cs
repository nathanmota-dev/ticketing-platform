using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using ticketing_platform.Common;
using ticketing_platform.Controllers;
using ticketing_platform.DTOs;
using ticketing_platform.Models;
using ticketing_platform.Services;
using ticketing_platform.Services.Payments;
using ticketing_platform.Services.Security;

namespace TicketingPlatform.Tests.Controllers;

/// <summary>
/// Checks that the controller passes the caller to the service and turns results into the right
/// HTTP responses. Business rules are covered in BookingServiceTests.
/// </summary>
public class BookingsControllerTests
{
    private static readonly Guid UserId = Guid.NewGuid();

    private readonly Mock<IBookingService> _service = new();
    private readonly Mock<IPaymentService> _payments = new();
    private readonly BookingsController _controller;

    public BookingsControllerTests()
    {
        _controller = new BookingsController(_service.Object, _payments.Object);
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, UserId.ToString()), new(ClaimTypes.Role, Role.Names.Customer) };
        _controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) }
        };
    }

    private void LogOut() => _controller.ControllerContext.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity());

    private static BookingResponse Booking(BookingStatus status = BookingStatus.Pending) => new()
    {
        Id = Guid.NewGuid(),
        EventId = Guid.NewGuid(),
        EventName = "Show",
        EventStartsAt = DateTime.UtcNow.AddDays(1),
        Status = status,
        TotalAmount = 200m,
        ExpiresAt = DateTime.UtcNow.AddMinutes(10),
        ConfirmedAt = null,
        CreatedAt = DateTime.UtcNow,
        Items = []
    };

    private static void AssertError(IActionResult? result, ErrorCode code, int expectedStatus)
    {
        var error = Assert.IsType<ObjectResult>(result);
        Assert.Equal(expectedStatus, error.StatusCode);
        Assert.Equal(code, Assert.IsType<ErrorResponse>(error.Value).Code);
    }

    // ---- Reserve ----

    [Fact]
    public async Task Reserve_Returns201_WithLocationOfTheBooking()
    {
        var booking = Booking();
        _service
            .Setup(s => s.ReserveAsync(It.Is<CurrentUser>(c => c.UserId == UserId), It.IsAny<CreateBookingRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<BookingResponse>.Success(booking));

        var response = await _controller.Reserve(new CreateBookingRequest { EventId = booking.EventId }, CancellationToken.None);

        var created = Assert.IsType<CreatedAtActionResult>(response.Result);
        Assert.Equal(nameof(BookingsController.GetById), created.ActionName);
        Assert.Equal(booking.Id, created.RouteValues!["id"]);
        Assert.Same(booking, created.Value);
    }

    [Theory]
    [InlineData(ErrorCode.InvalidTickets, StatusCodes.Status400BadRequest)]
    [InlineData(ErrorCode.EventNotFound, StatusCodes.Status404NotFound)]
    [InlineData(ErrorCode.InvalidEventStatus, StatusCodes.Status409Conflict)]
    [InlineData(ErrorCode.EventAlreadyStarted, StatusCodes.Status409Conflict)]
    [InlineData(ErrorCode.TicketsUnavailable, StatusCodes.Status409Conflict)]
    public async Task Reserve_MapsErrors(ErrorCode code, int status)
    {
        _service
            .Setup(s => s.ReserveAsync(It.IsAny<CurrentUser>(), It.IsAny<CreateBookingRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<BookingResponse>.Failure(code));

        var response = await _controller.Reserve(new CreateBookingRequest(), CancellationToken.None);

        AssertError(response.Result, code, status);
    }

    [Fact]
    public async Task Reserve_Returns401_WithoutUserId()
    {
        LogOut();

        var response = await _controller.Reserve(new CreateBookingRequest(), CancellationToken.None);

        AssertError(response.Result, ErrorCode.Unauthorized, StatusCodes.Status401Unauthorized);
        _service.VerifyNoOtherCalls();
    }

    // ---- Checkout ----

    [Fact]
    public async Task Checkout_Returns200_WithTheCharge()
    {
        var bookingId = Guid.NewGuid();
        var checkout = new CheckoutResponse
        {
            PaymentId = Guid.NewGuid(),
            ClientSecret = "pi_123_secret_456",
            PublishableKey = "pk_test_123",
            Amount = 200m,
            Currency = "brl",
            ExpiresAt = DateTime.UtcNow.AddMinutes(10)
        };
        _payments
            .Setup(s => s.CheckoutAsync(bookingId, It.Is<CurrentUser>(c => c.UserId == UserId), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<CheckoutResponse>.Success(checkout));

        var response = await _controller.Checkout(bookingId, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(response.Result);
        Assert.Same(checkout, ok.Value);
    }

    [Theory]
    [InlineData(ErrorCode.BookingNotFound, StatusCodes.Status404NotFound)]
    [InlineData(ErrorCode.BookingExpired, StatusCodes.Status409Conflict)]
    [InlineData(ErrorCode.InvalidBookingStatus, StatusCodes.Status409Conflict)]
    [InlineData(ErrorCode.BookingBelowMinimumCharge, StatusCodes.Status409Conflict)]
    [InlineData(ErrorCode.HoldTooShort, StatusCodes.Status409Conflict)]
    [InlineData(ErrorCode.PaymentProviderUnavailable, StatusCodes.Status502BadGateway)]
    public async Task Checkout_MapsErrors(ErrorCode code, int status)
    {
        _payments
            .Setup(s => s.CheckoutAsync(It.IsAny<Guid>(), It.IsAny<CurrentUser>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<CheckoutResponse>.Failure(code));

        var response = await _controller.Checkout(Guid.NewGuid(), CancellationToken.None);

        AssertError(response.Result, code, status);
    }

    [Fact]
    public async Task Checkout_Returns401_WithoutUserId()
    {
        LogOut();

        var response = await _controller.Checkout(Guid.NewGuid(), CancellationToken.None);

        AssertError(response.Result, ErrorCode.Unauthorized, StatusCodes.Status401Unauthorized);
        _payments.VerifyNoOtherCalls();
    }

    // ---- Cancel ----

    [Fact]
    public async Task Cancel_Returns200()
    {
        var booking = Booking(BookingStatus.Cancelled);
        _service
            .Setup(s => s.CancelAsync(booking.Id, It.IsAny<CurrentUser>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<BookingResponse>.Success(booking));

        var response = await _controller.Cancel(booking.Id, CancellationToken.None);

        Assert.IsType<OkObjectResult>(response.Result);
    }

    [Theory]
    [InlineData(ErrorCode.PaymentInProgress, StatusCodes.Status409Conflict)]
    [InlineData(ErrorCode.PaymentProviderUnavailable, StatusCodes.Status502BadGateway)]
    public async Task Cancel_MapsPaymentErrors(ErrorCode code, int status)
    {
        _service
            .Setup(s => s.CancelAsync(It.IsAny<Guid>(), It.IsAny<CurrentUser>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<BookingResponse>.Failure(code));

        var response = await _controller.Cancel(Guid.NewGuid(), CancellationToken.None);

        AssertError(response.Result, code, status);
    }

    [Fact]
    public async Task Cancel_Returns409_WhenConfirmed()
    {
        _service
            .Setup(s => s.CancelAsync(It.IsAny<Guid>(), It.IsAny<CurrentUser>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<BookingResponse>.Failure(ErrorCode.InvalidBookingStatus));

        var response = await _controller.Cancel(Guid.NewGuid(), CancellationToken.None);

        AssertError(response.Result, ErrorCode.InvalidBookingStatus, StatusCodes.Status409Conflict);
    }

    // ---- GetById / Mine ----

    [Fact]
    public async Task GetById_Returns404_ForBookingOfAnotherUser()
    {
        _service
            .Setup(s => s.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CurrentUser>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<BookingResponse>.Failure(ErrorCode.BookingNotFound));

        var response = await _controller.GetById(Guid.NewGuid(), CancellationToken.None);

        AssertError(response.Result, ErrorCode.BookingNotFound, StatusCodes.Status404NotFound);
    }

    [Fact]
    public async Task Mine_Returns200_WithTheCallersPage()
    {
        var page = new PagedResponse<BookingSummaryResponse> { Items = [], Page = 1, PageSize = 20, Total = 0 };
        _service
            .Setup(s => s.ListMineAsync(It.Is<CurrentUser>(c => c.UserId == UserId), It.IsAny<BookingQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<PagedResponse<BookingSummaryResponse>>.Success(page));

        var response = await _controller.Mine(new BookingQuery(), CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(response.Result);
        Assert.Same(page, ok.Value);
    }
}
