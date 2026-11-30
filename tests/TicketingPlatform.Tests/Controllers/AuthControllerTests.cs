using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using ticketing_platform.Common;
using ticketing_platform.Controllers;
using ticketing_platform.DTOs;
using ticketing_platform.Services;
using ticketing_platform.Services.Security;

namespace TicketingPlatform.Tests.Controllers;

/// <summary>
/// Checks the HTTP side of login: the cookie sign-in/sign-out and the status codes.
/// Business rules are covered in AuthServiceTests.
/// </summary>
public class AuthControllerTests
{
    private readonly Mock<IAuthService> _authService = new();
    private readonly Mock<IUserService> _userService = new();
    private readonly Mock<IAuthenticationService> _authentication = new();
    private readonly AuthController _controller;

    public AuthControllerTests()
    {
        var services = new ServiceCollection()
            .AddSingleton(_authentication.Object)
            .BuildServiceProvider();

        _controller = new AuthController(_authService.Object, _userService.Object)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { RequestServices = services }
            }
        };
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

    private void LogInAs(UserResponse user, Guid sessionId) =>
        _controller.ControllerContext.HttpContext.User = SessionClaims.CreatePrincipal(user, sessionId);

    // ---- Register ----

    [Fact]
    public async Task Register_Returns201_PointingToTheUser()
    {
        var user = SampleUser();
        _authService
            .Setup(s => s.RegisterAsync(It.IsAny<RegisterRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<UserResponse>.Success(user));

        var response = await _controller.Register(new RegisterRequest(), CancellationToken.None);

        var created = Assert.IsType<CreatedAtActionResult>(response.Result);
        Assert.Equal(nameof(UsersController.GetById), created.ActionName);
        Assert.Equal("Users", created.ControllerName);
        Assert.Equal(user.Id, created.RouteValues!["id"]);
        Assert.Same(user, created.Value);
    }

    [Fact]
    public async Task Register_Returns409_WhenTheEmailIsInUse()
    {
        _authService
            .Setup(s => s.RegisterAsync(It.IsAny<RegisterRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<UserResponse>.Failure(ErrorCode.EmailAlreadyInUse));

        var response = await _controller.Register(new RegisterRequest(), CancellationToken.None);

        var error = Assert.IsType<ObjectResult>(response.Result);
        Assert.Equal(StatusCodes.Status409Conflict, error.StatusCode);
    }

    // ---- Login ----

    [Fact]
    public async Task Login_SignsInWithASessionCookie_ThatExpiresWithTheSession()
    {
        var user = SampleUser();
        var sessionId = Guid.NewGuid();
        // AuthenticationProperties stores dates with whole-second precision.
        var expiresAt = new DateTime(2030, 1, 4, 12, 0, 0, DateTimeKind.Utc);
        _authService
            .Setup(s => s.LoginAsync(It.IsAny<LoginRequest>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<LoginResult>.Success(new LoginResult
            {
                User = user,
                SessionId = sessionId,
                ExpiresAt = expiresAt
            }));

        ClaimsPrincipal? principal = null;
        AuthenticationProperties? properties = null;
        _authentication
            .Setup(a => a.SignInAsync(
                It.IsAny<HttpContext>(), CookieAuthenticationDefaults.AuthenticationScheme,
                It.IsAny<ClaimsPrincipal>(), It.IsAny<AuthenticationProperties?>()))
            .Callback<HttpContext, string?, ClaimsPrincipal, AuthenticationProperties?>((_, _, p, props) =>
            {
                principal = p;
                properties = props;
            })
            .Returns(Task.CompletedTask);

        var response = await _controller.Login(new LoginRequest(), CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(response.Result);
        Assert.Same(user, ok.Value);

        Assert.NotNull(principal);
        Assert.Equal(sessionId, SessionClaims.GetSessionId(principal));
        Assert.Equal(user.Id, SessionClaims.GetUserId(principal));
        Assert.True(principal.IsInRole("customer"));

        Assert.NotNull(properties);
        Assert.True(properties.IsPersistent);
        Assert.False(properties.AllowRefresh);
        Assert.Equal(new DateTimeOffset(expiresAt), properties.ExpiresUtc);
    }

    [Fact]
    public async Task Login_Returns401_AndDoesNotSignIn_WhenCredentialsAreInvalid()
    {
        _authService
            .Setup(s => s.LoginAsync(It.IsAny<LoginRequest>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<LoginResult>.Failure(ErrorCode.InvalidCredentials));

        var response = await _controller.Login(new LoginRequest(), CancellationToken.None);

        var error = Assert.IsType<ObjectResult>(response.Result);
        Assert.Equal(StatusCodes.Status401Unauthorized, error.StatusCode);
        Assert.Equal(ErrorCode.InvalidCredentials, Assert.IsType<ErrorResponse>(error.Value).Code);
        _authentication.Verify(a => a.SignInAsync(
            It.IsAny<HttpContext>(), It.IsAny<string?>(), It.IsAny<ClaimsPrincipal>(), It.IsAny<AuthenticationProperties?>()),
            Times.Never);
    }

    // ---- Logout ----

    [Fact]
    public async Task Logout_RevokesTheCurrentSession_SignsOut_AndReturns204()
    {
        var sessionId = Guid.NewGuid();
        LogInAs(SampleUser(), sessionId);
        _authService
            .Setup(s => s.LogoutAsync(sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult.Success());

        var response = await _controller.Logout(CancellationToken.None);

        Assert.IsType<NoContentResult>(response);
        _authService.Verify(s => s.LogoutAsync(sessionId, It.IsAny<CancellationToken>()), Times.Once);
        _authentication.Verify(a => a.SignOutAsync(
            It.IsAny<HttpContext>(), CookieAuthenticationDefaults.AuthenticationScheme, It.IsAny<AuthenticationProperties?>()),
            Times.Once);
    }

    // ---- Me ----

    [Fact]
    public async Task Me_ReturnsTheLoggedInUser()
    {
        var user = SampleUser();
        LogInAs(user, Guid.NewGuid());
        _userService
            .Setup(s => s.GetByIdAsync(user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<UserResponse>.Success(user));

        var response = await _controller.Me(CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(response.Result);
        Assert.Same(user, ok.Value);
    }

    [Fact]
    public async Task Me_Returns401_WhenThereIsNoUserIdClaim()
    {
        var response = await _controller.Me(CancellationToken.None);

        var error = Assert.IsType<ObjectResult>(response.Result);
        Assert.Equal(StatusCodes.Status401Unauthorized, error.StatusCode);
    }
}
