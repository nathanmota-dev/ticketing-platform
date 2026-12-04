using Microsoft.Extensions.Options;
using ticketing_platform.Common;
using ticketing_platform.DTOs;

namespace ticketing_platform.Services.Security;

/// <summary>
/// Refuses a request that changes data when a browser sent it from a page on another site that isn't in
/// <c>Cors:AllowedOrigins</c>. CORS alone doesn't stop it: a cross-site form post is sent with the cookie (when it's
/// <c>SameSite=None</c>) before the browser looks at any CORS header. Requests without an <c>Origin</c> don't come
/// from a page on another site (curl, Postman, the Stripe webhook) and pass.
/// </summary>
public static class CrossSiteRequestGuard
{
    /// <summary>Goes after <c>UseCors()</c> and before <c>UseAuthentication()</c>, so a refused request never reaches the database.</summary>
    public static IApplicationBuilder UseCrossSiteRequestGuard(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            var cors = context.RequestServices.GetRequiredService<IOptions<CorsSettings>>().Value;

            if (IsAllowed(context.Request, cors))
            {
                await next(context);
                return;
            }

            context.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger(typeof(CrossSiteRequestGuard))
                .LogWarning("Refused {Method} {Path} from origin {Origin}",
                    context.Request.Method, context.Request.Path, context.Request.Headers.Origin.ToString());

            context.Response.StatusCode = ErrorCatalog.Get(ErrorCode.Forbidden).StatusCode;
            await context.Response.WriteAsJsonAsync(ErrorResponse.From(ErrorCode.Forbidden));
        });

    /// <summary>
    /// Safe methods always pass. Others pass without an <c>Origin</c>, or from the API's own origin or an allowed one.
    /// </summary>
    public static bool IsAllowed(HttpRequest request, CorsSettings cors)
    {
        if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) ||
            HttpMethods.IsOptions(request.Method) || HttpMethods.IsTrace(request.Method))
        {
            return true;
        }

        var origin = request.Headers.Origin.ToString();

        if (string.IsNullOrEmpty(origin))
        {
            return true;
        }

        return cors.Allows(origin) ||
               CorsSettings.Normalize(origin) == CorsSettings.Normalize($"{request.Scheme}://{request.Host}");
    }
}
