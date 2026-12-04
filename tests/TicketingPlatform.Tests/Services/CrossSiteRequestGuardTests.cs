using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ticketing_platform.Services.Security;

namespace TicketingPlatform.Tests.Services;

public class CrossSiteRequestGuardTests
{
    private static readonly CorsSettings Cors = new() { AllowedOrigins = ["https://front.example.com"] };

    private static HttpRequest Request(string method, string? origin)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("api.example.com");

        if (origin is not null)
        {
            context.Request.Headers.Origin = origin;
        }

        return context.Request;
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("HEAD")]
    [InlineData("OPTIONS")]
    public void IsAllowed_LetsSafeMethodsThrough_FromAnyOrigin(string method)
    {
        Assert.True(CrossSiteRequestGuard.IsAllowed(Request(method, "https://evil.example.com"), Cors));
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public void IsAllowed_RefusesWrites_FromAnotherSite(string method)
    {
        Assert.False(CrossSiteRequestGuard.IsAllowed(Request(method, "https://evil.example.com"), Cors));
    }

    [Fact]
    public void IsAllowed_RefusesWrites_FromAnOpaqueOrigin()
    {
        Assert.False(CrossSiteRequestGuard.IsAllowed(Request("POST", "null"), Cors));
    }

    [Fact]
    public void IsAllowed_LetsWritesThrough_FromAnAllowedOrigin()
    {
        Assert.True(CrossSiteRequestGuard.IsAllowed(Request("POST", "https://front.example.com"), Cors));
    }

    [Fact]
    public void IsAllowed_LetsWritesThrough_FromTheApiItself()
    {
        Assert.True(CrossSiteRequestGuard.IsAllowed(Request("POST", "https://api.example.com"), new CorsSettings()));
    }

    [Fact]
    public void IsAllowed_LetsWritesThrough_WithoutOrigin()
    {
        // curl, Postman and the Stripe webhook send no Origin.
        Assert.True(CrossSiteRequestGuard.IsAllowed(Request("POST", null), new CorsSettings()));
    }

    [Fact]
    public async Task Middleware_AnswersForbidden_AndSkipsTheRest_WhenRefused()
    {
        var services = new ServiceCollection()
            .AddSingleton(Options.Create(Cors))
            .AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance)
            .BuildServiceProvider();
        var app = new ApplicationBuilder(services);
        var reachedNext = false;
        app.UseCrossSiteRequestGuard();
        app.Run(_ =>
        {
            reachedNext = true;
            return Task.CompletedTask;
        });

        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Method = "POST";
        context.Request.Headers.Origin = "https://evil.example.com";
        context.Response.Body = new MemoryStream();

        await app.Build()(context);

        Assert.False(reachedNext);
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        Assert.Contains("\"code\":\"Forbidden\"", await new StreamReader(context.Response.Body).ReadToEndAsync());
    }
}
