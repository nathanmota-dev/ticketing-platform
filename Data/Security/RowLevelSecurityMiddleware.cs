using ticketing_platform.Services.Security;

namespace ticketing_platform.Data.Security;

/// <summary>
/// Tells the database who is calling: after authentication, a logged-in user becomes the request's
/// <see cref="DbAccessContext"/>. Anonymous requests stay empty and see no private rows.
/// </summary>
public static class RowLevelSecurityMiddleware
{
    /// <summary>Goes right after <c>UseAuthentication()</c>, so a revoked session is already anonymous here.</summary>
    public static IApplicationBuilder UseRowLevelSecurity(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            if (SessionClaims.GetCurrentUser(context.User) is { } caller)
            {
                context.RequestServices.GetRequiredService<DbAccessContext>().AsUser(caller.UserId, caller.IsAdmin);
            }

            await next(context);
        });
}
