using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using ticketing_platform.Common;
using ticketing_platform.Controllers;
using ticketing_platform.DTOs;
using ticketing_platform.Services;

namespace TicketingPlatform.Tests.Controllers;

/// <summary>
/// Checks that the controller turns service results into the right HTTP responses.
/// Business rules are covered in UserServiceTests.
/// </summary>
public class UsersControllerTests
{
    private readonly Mock<IUserService> _service = new();
    private readonly UsersController _controller;

    public UsersControllerTests()
    {
        _controller = new UsersController(_service.Object);
    }

    private static UserResponse SampleUser() => new()
    {
        Id = Guid.NewGuid(),
        Name = "Maria",
        Email = "maria@example.com",
        Roles = ["customer"],
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow
    };

    [Fact]
    public async Task Create_Returns201_PointingToGetById()
    {
        var user = SampleUser();
        _service
            .Setup(s => s.CreateAsync(It.IsAny<CreateUserRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<UserResponse>.Success(user));

        var response = await _controller.Create(new CreateUserRequest(), CancellationToken.None);

        var created = Assert.IsType<CreatedAtActionResult>(response.Result);
        Assert.Equal(nameof(UsersController.GetById), created.ActionName);
        Assert.Equal(user.Id, created.RouteValues!["id"]);
        Assert.Same(user, created.Value);
    }

    [Theory]
    [InlineData(ErrorCode.EmailAlreadyInUse, StatusCodes.Status409Conflict)]
    [InlineData(ErrorCode.InvalidRoles, StatusCodes.Status400BadRequest)]
    public async Task Create_ReturnsCatalogStatusAndErrorBody_OnFailure(ErrorCode code, int expectedStatus)
    {
        _service
            .Setup(s => s.CreateAsync(It.IsAny<CreateUserRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<UserResponse>.Failure(code));

        var response = await _controller.Create(new CreateUserRequest(), CancellationToken.None);

        var error = Assert.IsType<ObjectResult>(response.Result);
        Assert.Equal(expectedStatus, error.StatusCode);
        Assert.Equal(code, Assert.IsType<ErrorResponse>(error.Value).Code);
    }

    [Fact]
    public async Task GetById_Returns404_WhenUserNotFound()
    {
        _service
            .Setup(s => s.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<UserResponse>.Failure(ErrorCode.UserNotFound));

        var response = await _controller.GetById(Guid.NewGuid(), CancellationToken.None);

        var error = Assert.IsType<ObjectResult>(response.Result);
        Assert.Equal(StatusCodes.Status404NotFound, error.StatusCode);
    }

    [Fact]
    public async Task Update_Returns200_WithUpdatedUser()
    {
        var user = SampleUser();
        _service
            .Setup(s => s.UpdateAsync(user.Id, It.IsAny<UpdateUserRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<UserResponse>.Success(user));

        var response = await _controller.Update(user.Id, new UpdateUserRequest(), CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(response.Result);
        Assert.Same(user, ok.Value);
    }

    [Fact]
    public async Task UpdateRoles_Returns200_WithUpdatedUser()
    {
        var user = SampleUser();
        _service
            .Setup(s => s.UpdateRolesAsync(user.Id, It.IsAny<UpdateUserRolesRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<UserResponse>.Success(user));

        var response = await _controller.UpdateRoles(user.Id, new UpdateUserRolesRequest(), CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(response.Result);
        Assert.Same(user, ok.Value);
    }

    [Theory]
    [InlineData(ErrorCode.LastAdmin, StatusCodes.Status409Conflict)]
    [InlineData(ErrorCode.InvalidRoles, StatusCodes.Status400BadRequest)]
    [InlineData(ErrorCode.UserNotFound, StatusCodes.Status404NotFound)]
    public async Task UpdateRoles_ReturnsCatalogStatusAndErrorBody_OnFailure(ErrorCode code, int expectedStatus)
    {
        _service
            .Setup(s => s.UpdateRolesAsync(It.IsAny<Guid>(), It.IsAny<UpdateUserRolesRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<UserResponse>.Failure(code));

        var response = await _controller.UpdateRoles(Guid.NewGuid(), new UpdateUserRolesRequest(), CancellationToken.None);

        var error = Assert.IsType<ObjectResult>(response.Result);
        Assert.Equal(expectedStatus, error.StatusCode);
        Assert.Equal(code, Assert.IsType<ErrorResponse>(error.Value).Code);
    }

    [Fact]
    public async Task Delete_Returns409_WhenItIsTheLastAdmin()
    {
        _service
            .Setup(s => s.DeleteAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult.Failure(ErrorCode.LastAdmin));

        var response = await _controller.Delete(Guid.NewGuid(), CancellationToken.None);

        var error = Assert.IsType<ObjectResult>(response);
        Assert.Equal(StatusCodes.Status409Conflict, error.StatusCode);
        Assert.Equal(ErrorCode.LastAdmin, Assert.IsType<ErrorResponse>(error.Value).Code);
    }

    [Fact]
    public async Task Delete_Returns204_OnSuccess()
    {
        _service
            .Setup(s => s.DeleteAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult.Success());

        var response = await _controller.Delete(Guid.NewGuid(), CancellationToken.None);

        Assert.IsType<NoContentResult>(response);
    }
}
