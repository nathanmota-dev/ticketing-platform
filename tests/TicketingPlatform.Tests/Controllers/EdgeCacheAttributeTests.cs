using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using ticketing_platform.Controllers;
using ticketing_platform.Controllers.Filters;

namespace TicketingPlatform.Tests.Controllers;

/// <summary>
/// The CDN cache header: only a 200 to an anonymous caller is public for shared caches; logged-in callers and errors
/// are never stored. And it's only on the public reads that are the same for everyone.
/// </summary>
public class EdgeCacheAttributeTests
{
    private static string CacheControlFor(IActionResult result, bool loggedIn = false, int seconds = 10)
    {
        var identity = loggedIn
            ? new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString())], "test")
            : new ClaimsIdentity();
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(identity) };
        var action = new ActionContext(http, new RouteData(), new ActionDescriptor());
        var context = new ResultExecutingContext(action, [], result, controller: new object());

        new EdgeCacheAttribute(seconds).OnResultExecuting(context);

        return http.Response.Headers.CacheControl.ToString();
    }

    // ---- Header ----

    [Fact]
    public void Filter_MakesTheResponsePublicForSharedCaches_WhenAnonymousAnd200()
    {
        Assert.Equal("public, max-age=0, s-maxage=60", CacheControlFor(new OkObjectResult(new { }), seconds: 60));
    }

    [Fact]
    public void Filter_KeepsTheResponseOutOfTheCdn_WhenLoggedIn()
    {
        Assert.Equal("private, no-store", CacheControlFor(new OkObjectResult(new { }), loggedIn: true));
    }

    [Theory]
    [InlineData(StatusCodes.Status400BadRequest)]
    [InlineData(StatusCodes.Status404NotFound)]
    public void Filter_ForbidsStoring_WhenNot200(int status)
    {
        Assert.Equal("no-store", CacheControlFor(new ObjectResult(new { }) { StatusCode = status }));
    }

    // ---- Where it applies ----

    [Theory]
    [InlineData(typeof(EventsController), nameof(EventsController.List), EdgeCacheAttribute.EventSeconds)]
    [InlineData(typeof(EventsController), nameof(EventsController.GetById), EdgeCacheAttribute.EventSeconds)]
    [InlineData(typeof(VenuesController), nameof(VenuesController.List), EdgeCacheAttribute.VenueSeconds)]
    [InlineData(typeof(VenuesController), nameof(VenuesController.GetById), EdgeCacheAttribute.VenueSeconds)]
    public void PublicReads_AreCachedAtTheEdge(Type controller, string action, int seconds)
    {
        var attribute = controller.GetMethod(action)!.GetCustomAttribute<EdgeCacheAttribute>();

        Assert.NotNull(attribute);
        Assert.Equal(seconds, attribute.Seconds);
    }

    [Fact]
    public void SeatMapAndStream_AreNeverCachedAtTheEdge()
    {
        // The seat map changes in real time: a cached copy would break the "ready" of the SSE stream.
        var actions = new[] { typeof(TicketsController), typeof(SeatStreamController) }
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly));

        Assert.All(actions, method => Assert.Null(method.GetCustomAttribute<EdgeCacheAttribute>()));
    }
}
