using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ticketing_platform.Common;
using ticketing_platform.DTOs;
using ticketing_platform.Services;
using ticketing_platform.Services.Security;

namespace ticketing_platform.Controllers;

/// <summary>
/// Account creation and cookie-based login. The session lives in the database, so it can be revoked.
/// </summary>
[Route("api/auth")]
[Tags("Auth")]
public sealed class AuthController(IAuthService authService, IUserService userService) : ApiControllerBase
{
    /// <summary>
    /// Creates an account with the <c>customer</c> role. Doesn't log in: call <c>POST /api/auth/login</c> next.
    /// </summary>
    /// <param name="request">Name, email and password.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="201">Account created. The <c>Location</c> header points to the user.</response>
    /// <response code="400">Invalid fields (<c>InvalidParameters</c>).</response>
    /// <response code="409">Email already in use (<c>EmailAlreadyInUse</c>).</response>
    [HttpPost("register")]
    [AllowAnonymous]
    [ProducesResponseType<UserResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<UserResponse>> Register(
        [FromBody] RegisterRequest request, CancellationToken cancellationToken)
    {
        var result = await authService.RegisterAsync(request, cancellationToken);
        return FromResult(result, user =>
            CreatedAtAction(nameof(UsersController.GetById), "Users", new { id = user.Id }, user));
    }

    /// <summary>
    /// Logs in and sets the session cookie. The session lasts a fixed time and isn't extended by use.
    /// </summary>
    /// <param name="request">Email and password.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="200">Logged in. The response sets the session cookie.</response>
    /// <response code="400">Invalid fields (<c>InvalidParameters</c>).</response>
    /// <response code="401">Wrong email or password (<c>InvalidCredentials</c>).</response>
    [HttpPost("login")]
    [AllowAnonymous]
    [ProducesResponseType<UserResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<UserResponse>> Login(
        [FromBody] LoginRequest request, CancellationToken cancellationToken)
    {
        var result = await authService.LoginAsync(
            request,
            HttpContext.Connection.RemoteIpAddress?.ToString(),
            Request.Headers.UserAgent.ToString(),
            cancellationToken);

        if (!result.IsSuccess)
        {
            return Error(result.Error!.Value);
        }

        var login = result.Data!;

        await HttpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            SessionClaims.CreatePrincipal(login.User, login.SessionId),
            new AuthenticationProperties
            {
                // Persistent, so the cookie survives closing the browser until the session expires.
                IsPersistent = true,
                IssuedUtc = DateTimeOffset.UtcNow,
                ExpiresUtc = login.ExpiresAt,
                AllowRefresh = false
            });

        return Ok(login.User);
    }

    /// <summary>
    /// Ends the current session in the database and clears the cookie.
    /// </summary>
    /// <param name="cancellationToken"></param>
    /// <response code="204">Logged out.</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    [HttpPost("logout")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        var sessionId = SessionClaims.GetSessionId(User);
        if (sessionId is not null)
        {
            await authService.LogoutAsync(sessionId.Value, cancellationToken);
        }

        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);

        return NoContent();
    }

    /// <summary>
    /// Gets the logged-in user.
    /// </summary>
    /// <param name="cancellationToken"></param>
    /// <response code="200">The logged-in user.</response>
    /// <response code="401">Not logged in, or the session was revoked or expired (<c>Unauthorized</c>).</response>
    [HttpGet("me")]
    [Authorize]
    [ProducesResponseType<UserResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<UserResponse>> Me(CancellationToken cancellationToken)
    {
        var userId = SessionClaims.GetUserId(User);
        if (userId is null)
        {
            return Error(ErrorCode.Unauthorized);
        }

        var result = await userService.GetByIdAsync(userId.Value, cancellationToken);
        return FromResult(result, user => Ok(user));
    }
}
