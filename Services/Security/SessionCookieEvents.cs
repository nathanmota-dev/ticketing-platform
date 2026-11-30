using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using ticketing_platform.Common;
using ticketing_platform.DTOs;

namespace ticketing_platform.Services.Security;

/// <summary>
/// Hooks into the cookie authentication handler.
/// <list type="bullet">
/// <item>Checks the session in the database on every request, so a revoked session stops working at once
/// even though the cookie itself is still valid.</item>
/// <item>Answers 401 and 403 with the API's <see cref="ErrorResponse"/> instead of redirecting to a login page.</item>
/// </list>
/// </summary>
public sealed class SessionCookieEvents(IAuthService authService, ILogger<SessionCookieEvents> logger)
    : CookieAuthenticationEvents
{
    public override async Task ValidatePrincipal(CookieValidatePrincipalContext context)
    {
        var sessionId = SessionClaims.GetSessionId(context.Principal);

        if (sessionId is not null &&
            await authService.IsSessionActiveAsync(sessionId.Value, context.HttpContext.RequestAborted))
        {
            return;
        }

        logger.LogInformation("Rejected cookie for session {SessionId}", sessionId);

        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    }

    public override Task RedirectToLogin(RedirectContext<CookieAuthenticationOptions> context) =>
        WriteError(context.HttpContext, ErrorCode.Unauthorized);

    public override Task RedirectToAccessDenied(RedirectContext<CookieAuthenticationOptions> context) =>
        WriteError(context.HttpContext, ErrorCode.Forbidden);

    private static Task WriteError(HttpContext httpContext, ErrorCode code)
    {
        httpContext.Response.StatusCode = ErrorCatalog.Get(code).StatusCode;
        return httpContext.Response.WriteAsJsonAsync(ErrorResponse.From(code));
    }
}
