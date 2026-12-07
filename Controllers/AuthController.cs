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
    /// Creates an account as a <c>customer</c> (default) or an <c>organizer</c>, with no admin approval.
    /// Doesn't log in: call <c>POST /api/auth/login</c> next.
    /// </summary>
    /// <param name="request">Name, email, password and role.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="201">Account created. The body is the new user.</response>
    /// <response code="400">Invalid fields, or a role other than <c>customer</c> and <c>organizer</c> (<c>InvalidParameters</c>).</response>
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
        // No Location header: the route that reads a user by id is admin only.
        return FromResult(result, user => StatusCode(StatusCodes.Status201Created, user));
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

    /// <summary>
    /// Changes the logged-in user's name, email and password. Roles can't be changed here.
    /// Ends every other session of the user; the current one stays and its cookie is re-issued
    /// with the new data, keeping the same expiration.
    /// </summary>
    /// <param name="request">New name and email, and optionally a new password with the current one.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="200">The updated user.</response>
    /// <response code="400">Invalid fields (<c>InvalidParameters</c>), or a new password without the right current one (<c>InvalidCurrentPassword</c>).</response>
    /// <response code="401">Not logged in, or the session was revoked or expired (<c>Unauthorized</c>).</response>
    /// <response code="409">Email already in use by another user (<c>EmailAlreadyInUse</c>).</response>
    [HttpPut("me")]
    [Authorize]
    [ProducesResponseType<UserResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<UserResponse>> UpdateMe(
        [FromBody] UpdateProfileRequest request, CancellationToken cancellationToken)
    {
        var userId = SessionClaims.GetUserId(User);
        var sessionId = SessionClaims.GetSessionId(User);
        if (userId is null || sessionId is null)
        {
            return Error(ErrorCode.Unauthorized);
        }

        var result = await userService.UpdateProfileAsync(userId.Value, sessionId.Value, request, cancellationToken);
        if (!result.IsSuccess)
        {
            return Error(result.Error!.Value);
        }

        var user = result.Data!;

        // The cookie holds the name and email, so it's re-issued for the same session.
        // The expiration is copied from the current cookie: editing the profile doesn't extend the session.
        var current = await HttpContext.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);

        await HttpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            SessionClaims.CreatePrincipal(user, sessionId.Value),
            new AuthenticationProperties
            {
                IsPersistent = true,
                IssuedUtc = current.Properties?.IssuedUtc,
                ExpiresUtc = current.Properties?.ExpiresUtc,
                AllowRefresh = false
            });

        return Ok(user);
    }
}
