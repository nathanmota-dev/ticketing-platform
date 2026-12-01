using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.Cookies;
using ticketing_platform.DTOs;
using ticketing_platform.Models;

namespace ticketing_platform.Services.Security;

/// <summary>
/// Builds the identity stored in the auth cookie and reads it back. The session id is what makes
/// the cookie revocable: <see cref="SessionCookieEvents"/> checks it against the database on every request.
/// </summary>
public static class SessionClaims
{
    public static ClaimsPrincipal CreatePrincipal(UserResponse user, Guid sessionId)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Sid, sessionId.ToString()),
            new(ClaimTypes.Name, user.Name),
            new(ClaimTypes.Email, user.Email)
        };
        claims.AddRange(user.Roles.Select(role => new Claim(ClaimTypes.Role, role)));

        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        return new ClaimsPrincipal(identity);
    }

    /// <summary>The logged-in user's id, or null when the claim is missing or malformed.</summary>
    public static Guid? GetUserId(ClaimsPrincipal? principal) =>
        ParseGuid(principal?.FindFirstValue(ClaimTypes.NameIdentifier));

    /// <summary>The session id, or null when the claim is missing or malformed.</summary>
    public static Guid? GetSessionId(ClaimsPrincipal? principal) =>
        ParseGuid(principal?.FindFirstValue(ClaimTypes.Sid));

    /// <summary>The logged-in user and whether they're an admin, or null when the user id claim is missing.</summary>
    public static CurrentUser? GetCurrentUser(ClaimsPrincipal? principal) =>
        GetUserId(principal) is { } userId
            ? new CurrentUser(userId, principal!.IsInRole(Role.Names.Admin))
            : null;

    private static Guid? ParseGuid(string? value) =>
        Guid.TryParse(value, out var id) ? id : null;
}
