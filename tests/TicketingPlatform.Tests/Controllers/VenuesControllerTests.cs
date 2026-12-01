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
/// HTTP responses. Business rules are covered in VenueServiceTests.
/// </summary>
public class VenuesControllerTests
{
    private static readonly Guid UserId = Guid.NewGuid();

    private readonly Mock<IVenueService> _service = new();
    private readonly VenuesController _controller;

    public VenuesControllerTests()
    {
        _controller = new VenuesController(_service.Object);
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

    private static VenueResponse SampleVenue() => new()
    {
        Id = Guid.NewGuid(),
        Name = "Allianz Parque",
        Address = "Av. Francisco Matarazzo, 1705",
        City = "São Paulo",
        State = "SP",
        Country = "BR",
        Capacity = 100,
        CreatedById = UserId,
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow,
        Sections = []
    };

    private static VenueSectionResponse SampleSection() => new()
    {
        Id = Guid.NewGuid(),
        Name = "Pista",
        Type = VenueSectionType.GeneralAdmission,
        Capacity = 100,
        Rows = []
    };

    // ---- Create ----

    [Theory]
    [InlineData(Role.Names.Organizer, false)]
    [InlineData(Role.Names.Admin, true)]
    public async Task Create_Returns201_PointingToGetById_AndPassesTheCaller(string role, bool expectedIsAdmin)
    {
        LogInAs(role);
        var venue = SampleVenue();
        _service
            .Setup(s => s.CreateAsync(It.IsAny<CurrentUser>(), It.IsAny<CreateVenueRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<VenueResponse>.Success(venue));

        var response = await _controller.Create(new CreateVenueRequest(), CancellationToken.None);

        var created = Assert.IsType<CreatedAtActionResult>(response.Result);
        Assert.Equal(nameof(VenuesController.GetById), created.ActionName);
        Assert.Equal(venue.Id, created.RouteValues!["id"]);
        Assert.Same(venue, created.Value);
        _service.Verify(s => s.CreateAsync(
            new CurrentUser(UserId, expectedIsAdmin), It.IsAny<CreateVenueRequest>(), It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task Create_Returns401_WhenTheUserIdClaimIsMissing()
    {
        _controller.ControllerContext.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity());

        var response = await _controller.Create(new CreateVenueRequest(), CancellationToken.None);

        var error = Assert.IsType<ObjectResult>(response.Result);
        Assert.Equal(StatusCodes.Status401Unauthorized, error.StatusCode);
        _service.VerifyNoOtherCalls();
    }

    // ---- GetById ----

    [Fact]
    public async Task GetById_Returns404_WhenVenueNotFound()
    {
        _service
            .Setup(s => s.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<VenueResponse>.Failure(ErrorCode.VenueNotFound));

        var response = await _controller.GetById(Guid.NewGuid(), CancellationToken.None);

        var error = Assert.IsType<ObjectResult>(response.Result);
        Assert.Equal(StatusCodes.Status404NotFound, error.StatusCode);
        Assert.Equal(ErrorCode.VenueNotFound, Assert.IsType<ErrorResponse>(error.Value).Code);
    }

    // ---- Update ----

    [Theory]
    [InlineData(ErrorCode.Forbidden, StatusCodes.Status403Forbidden)]
    [InlineData(ErrorCode.VenueNotFound, StatusCodes.Status404NotFound)]
    public async Task Update_ReturnsCatalogStatusAndErrorBody_OnFailure(ErrorCode code, int expectedStatus)
    {
        _service
            .Setup(s => s.UpdateAsync(It.IsAny<Guid>(), It.IsAny<CurrentUser>(), It.IsAny<UpdateVenueRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<VenueResponse>.Failure(code));

        var response = await _controller.Update(Guid.NewGuid(), new UpdateVenueRequest(), CancellationToken.None);

        var error = Assert.IsType<ObjectResult>(response.Result);
        Assert.Equal(expectedStatus, error.StatusCode);
        Assert.Equal(code, Assert.IsType<ErrorResponse>(error.Value).Code);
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

    // ---- Sections ----

    [Fact]
    public async Task AddSection_Returns201_WithTheSection()
    {
        var section = SampleSection();
        _service
            .Setup(s => s.AddSectionAsync(It.IsAny<Guid>(), It.IsAny<CurrentUser>(), It.IsAny<VenueSectionRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<VenueSectionResponse>.Success(section));

        var response = await _controller.AddSection(Guid.NewGuid(), new VenueSectionRequest(), CancellationToken.None);

        var created = Assert.IsType<ObjectResult>(response.Result);
        Assert.Equal(StatusCodes.Status201Created, created.StatusCode);
        Assert.Same(section, created.Value);
    }

    [Fact]
    public async Task UpdateSection_Returns409_WhenTheNameIsInUse()
    {
        _service
            .Setup(s => s.UpdateSectionAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CurrentUser>(), It.IsAny<VenueSectionRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<VenueSectionResponse>.Failure(ErrorCode.SectionNameInUse));

        var response = await _controller.UpdateSection(Guid.NewGuid(), Guid.NewGuid(), new VenueSectionRequest(), CancellationToken.None);

        var error = Assert.IsType<ObjectResult>(response.Result);
        Assert.Equal(StatusCodes.Status409Conflict, error.StatusCode);
        Assert.Equal(ErrorCode.SectionNameInUse, Assert.IsType<ErrorResponse>(error.Value).Code);
    }

    [Theory]
    [InlineData(ErrorCode.LastVenueSection, StatusCodes.Status409Conflict)]
    [InlineData(ErrorCode.VenueSectionNotFound, StatusCodes.Status404NotFound)]
    public async Task DeleteSection_ReturnsCatalogStatusAndErrorBody_OnFailure(ErrorCode code, int expectedStatus)
    {
        _service
            .Setup(s => s.DeleteSectionAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CurrentUser>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult.Failure(code));

        var response = await _controller.DeleteSection(Guid.NewGuid(), Guid.NewGuid(), CancellationToken.None);

        var error = Assert.IsType<ObjectResult>(response);
        Assert.Equal(expectedStatus, error.StatusCode);
        Assert.Equal(code, Assert.IsType<ErrorResponse>(error.Value).Code);
    }
}
