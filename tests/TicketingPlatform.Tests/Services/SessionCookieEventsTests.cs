using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ticketing_platform.DTOs;
using ticketing_platform.Services;
using ticketing_platform.Services.Security;

namespace TicketingPlatform.Tests.Services;

public class SessionCookieEventsTests
{
    private static readonly AuthenticationScheme Scheme = new(
        CookieAuthenticationDefaults.AuthenticationScheme, null, typeof(CookieAuthenticationHandler));

    private readonly Mock<IAuthService> _authService = new();
    private readonly Mock<IAuthenticationService> _authentication = new();
    private readonly SessionCookieEvents _events;
    private readonly DefaultHttpContext _httpContext;

    public SessionCookieEventsTests()
    {
        _events = new SessionCookieEvents(_authService.Object, NullLogger<SessionCookieEvents>.Instance);
        _httpContext = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddSingleton(_authentication.Object).BuildServiceProvider()
        };
    }

    private CookieValidatePrincipalContext ContextFor(ClaimsPrincipal principal) =>
        new(_httpContext, Scheme, new CookieAuthenticationOptions(),
            new AuthenticationTicket(principal, Scheme.Name));

    private static ClaimsPrincipal PrincipalWithSession(Guid sessionId) =>
        SessionClaims.CreatePrincipal(new UserResponse
        {
            Id = Guid.NewGuid(),
            Name = "Maria",
            Email = "maria@example.com",
            Roles = ["customer"],
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        }, sessionId);

    private void VerifySignedOut(Times times) =>
        _authentication.Verify(a => a.SignOutAsync(
            It.IsAny<HttpContext>(), CookieAuthenticationDefaults.AuthenticationScheme, It.IsAny<AuthenticationProperties?>()),
            times);

    [Fact]
    public async Task ValidatePrincipal_KeepsThePrincipal_WhenTheSessionIsActive()
    {
        var sessionId = Guid.NewGuid();
        _authService.Setup(s => s.IsSessionActiveAsync(sessionId, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var context = ContextFor(PrincipalWithSession(sessionId));

        await _events.ValidatePrincipal(context);

        Assert.NotNull(context.Principal);
        VerifySignedOut(Times.Never());
    }

    [Fact]
    public async Task ValidatePrincipal_RejectsAndSignsOut_WhenTheSessionIsRevokedOrExpired()
    {
        var sessionId = Guid.NewGuid();
        _authService.Setup(s => s.IsSessionActiveAsync(sessionId, It.IsAny<CancellationToken>())).ReturnsAsync(false);
        var context = ContextFor(PrincipalWithSession(sessionId));

        await _events.ValidatePrincipal(context);

        Assert.Null(context.Principal);
        VerifySignedOut(Times.Once());
    }

    [Fact]
    public async Task ValidatePrincipal_RejectsWithoutQueryingTheDatabase_WhenTheCookieHasNoSessionId()
    {
        var context = ContextFor(new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, "Maria")], CookieAuthenticationDefaults.AuthenticationScheme)));

        await _events.ValidatePrincipal(context);

        Assert.Null(context.Principal);
        _authService.Verify(s => s.IsSessionActiveAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        VerifySignedOut(Times.Once());
    }

    [Fact]
    public async Task RedirectToLogin_Answers401WithTheErrorBody_InsteadOfRedirecting()
    {
        _httpContext.Response.Body = new MemoryStream();
        var context = new RedirectContext<CookieAuthenticationOptions>(
            _httpContext, Scheme, new CookieAuthenticationOptions(), new AuthenticationProperties(), "/Account/Login");

        await _events.RedirectToLogin(context);

        Assert.Equal(StatusCodes.Status401Unauthorized, _httpContext.Response.StatusCode);
        Assert.False(_httpContext.Response.Headers.ContainsKey("Location"));
        _httpContext.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(_httpContext.Response.Body);
        Assert.Equal("Unauthorized", body.RootElement.GetProperty("code").GetString());
    }
}
