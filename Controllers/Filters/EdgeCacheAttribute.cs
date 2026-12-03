using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace ticketing_platform.Controllers.Filters;

/// <summary>
/// Lets the CDN in front of the API (Cloudflare, or nginx locally) cache a public read for <see cref="Seconds"/>.
/// A <c>200</c> to an anonymous caller gets <c>Cache-Control: public, max-age=0, s-maxage=N</c>: shared caches keep it
/// for N seconds, browsers don't keep it. A logged-in caller gets <c>private, no-store</c> (a draft or anything else
/// only they see never lands in the CDN), and any other status gets <c>no-store</c>, so the CDN's default TTLs for
/// errors (Cloudflare keeps a 404 for minutes) don't apply. Without a CDN the header is harmless, so there's no flag.
/// Only for reads that are the same for every anonymous caller; never for the seat map, which changes in real time.
/// See Docs/borda.md.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class EdgeCacheAttribute(int seconds) : Attribute, IResultFilter
{
    /// <summary>Events (list and details): short, so a cancellation or an edit shows up quickly.</summary>
    public const int EventSeconds = 10;

    /// <summary>Venues and their seat layout: they rarely change.</summary>
    public const int VenueSeconds = 60;

    /// <summary>How long shared caches keep the response.</summary>
    public int Seconds { get; } = seconds;

    public void OnResultExecuting(ResultExecutingContext context)
    {
        var http = context.HttpContext;
        var status = (context.Result as IStatusCodeActionResult)?.StatusCode ?? http.Response.StatusCode;

        http.Response.Headers.CacheControl = http.User.Identity?.IsAuthenticated == true
            ? "private, no-store"
            : status == StatusCodes.Status200OK
                ? $"public, max-age=0, s-maxage={Seconds}"
                : "no-store";
    }

    public void OnResultExecuted(ResultExecutedContext context)
    {
    }
}
