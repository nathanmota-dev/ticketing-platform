using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using ticketing_platform.Common;
using ticketing_platform.DTOs;
using ticketing_platform.Models;
using ticketing_platform.Repositories;
using ticketing_platform.Services;
using ticketing_platform.Services.Security;

namespace TicketingPlatform.Tests.Services;

public class AuthServiceTests
{
    private static readonly Role Customer = Role.Defined.Single(r => r.Name == Role.Names.Customer);

    private readonly Mock<IUserService> _userService = new();
    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<ISessionRepository> _sessions = new();
    private readonly Mock<IPasswordHasher> _hasher = new();
    private readonly AuthService _service;

    public AuthServiceTests()
    {
        _hasher.Setup(h => h.Verify(It.IsAny<string>(), It.IsAny<string>()))
            .Returns<string, string>((password, hash) => hash == $"hashed:{password}");

        _service = new AuthService(
            _userService.Object,
            _users.Object,
            _sessions.Object,
            _hasher.Object,
            Options.Create(new AuthSettings { SessionLifetime = TimeSpan.FromDays(3) }),
            NullLogger<AuthService>.Instance);
    }

    private User GivenUser(string email = "maria@example.com", string password = "s3nha-forte")
    {
        var user = new User
        {
            Name = "Maria",
            Email = email,
            PasswordHash = $"hashed:{password}",
            Roles = [Customer]
        };
        _users.Setup(u => u.GetByEmailAsync(email, It.IsAny<CancellationToken>())).ReturnsAsync(user);
        return user;
    }

    // ---- Register ----

    [Fact]
    public async Task Register_CreatesACustomer_WhenNoRoleIsChosen()
    {
        CreateUserRequest? sent = null;
        _userService
            .Setup(s => s.CreateAsync(It.IsAny<CreateUserRequest>(), It.IsAny<CancellationToken>()))
            .Callback<CreateUserRequest, CancellationToken>((request, _) => sent = request)
            .ReturnsAsync(ServiceResult<UserResponse>.Failure(ErrorCode.EmailAlreadyInUse));

        var result = await _service.RegisterAsync(new RegisterRequest
        {
            Name = "Maria",
            Email = "maria@example.com",
            Password = "s3nha-forte"
        });

        Assert.Equal(ErrorCode.EmailAlreadyInUse, result.Error);
        Assert.NotNull(sent);
        Assert.Equal("Maria", sent.Name);
        Assert.Equal("maria@example.com", sent.Email);
        Assert.Equal("s3nha-forte", sent.Password);
        Assert.Equal([Role.Names.Customer], sent.Roles);
    }

    [Theory]
    [InlineData(Role.Names.Customer)]
    [InlineData(Role.Names.Organizer)]
    public async Task Register_CreatesTheUserWithOnlyTheChosenRole(string role)
    {
        CreateUserRequest? sent = null;
        _userService
            .Setup(s => s.CreateAsync(It.IsAny<CreateUserRequest>(), It.IsAny<CancellationToken>()))
            .Callback<CreateUserRequest, CancellationToken>((request, _) => sent = request)
            .ReturnsAsync(ServiceResult<UserResponse>.Failure(ErrorCode.EmailAlreadyInUse));

        await _service.RegisterAsync(new RegisterRequest { Role = role });

        Assert.NotNull(sent);
        Assert.Equal([role], sent.Roles);
    }

    [Theory]
    [InlineData(Role.Names.Admin)]
    [InlineData("ADMIN")]
    [InlineData(" admin ")]
    public async Task Register_FailsWithInvalidRoles_AndDoesNotCreate_ForAdmin(string role)
    {
        var result = await _service.RegisterAsync(new RegisterRequest { Role = role });

        Assert.Equal(ErrorCode.InvalidRoles, result.Error);
        _userService.Verify(
            s => s.CreateAsync(It.IsAny<CreateUserRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---- Login ----

    [Fact]
    public async Task Login_OpensASessionThatExpiresAfterTheConfiguredLifetime()
    {
        var user = GivenUser();
        UserSession? added = null;
        _sessions.Setup(s => s.Add(It.IsAny<UserSession>())).Callback<UserSession>(s => added = s);

        var before = DateTime.UtcNow;
        var result = await _service.LoginAsync(
            new LoginRequest { Email = "  Maria@Example.COM ", Password = "s3nha-forte" },
            "203.0.113.7", "curl/8.0");

        Assert.True(result.IsSuccess);
        Assert.NotNull(added);
        Assert.Equal(user.Id, added.UserId);
        Assert.Equal("203.0.113.7", added.IpAddress);
        Assert.Equal("curl/8.0", added.UserAgent);
        Assert.Null(added.RevokedAt);
        Assert.InRange(added.CreatedAt, before, DateTime.UtcNow);
        Assert.Equal(TimeSpan.FromDays(3), added.ExpiresAt - added.CreatedAt);
        _sessions.Verify(s => s.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);

        Assert.Equal(added.Id, result.Data!.SessionId);
        Assert.Equal(added.ExpiresAt, result.Data.ExpiresAt);
        Assert.Equal(user.Id, result.Data.User.Id);
    }

    [Fact]
    public async Task Login_FailsWithInvalidCredentials_WhenThePasswordIsWrong()
    {
        GivenUser();

        var result = await _service.LoginAsync(
            new LoginRequest { Email = "maria@example.com", Password = "senha-errada" }, null, null);

        Assert.Equal(ErrorCode.InvalidCredentials, result.Error);
        _sessions.Verify(s => s.Add(It.IsAny<UserSession>()), Times.Never);
        _sessions.Verify(s => s.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Login_FailsWithInvalidCredentials_AndStillChecksAPassword_WhenTheEmailDoesNotExist()
    {
        var result = await _service.LoginAsync(
            new LoginRequest { Email = "ninguem@example.com", Password = "s3nha-forte" }, null, null);

        Assert.Equal(ErrorCode.InvalidCredentials, result.Error);
        // Same BCrypt cost as a real user, so response time doesn't reveal whether the email exists.
        _hasher.Verify(h => h.Verify("s3nha-forte", It.IsAny<string>()), Times.Once);
        _sessions.Verify(s => s.Add(It.IsAny<UserSession>()), Times.Never);
    }

    [Fact]
    public async Task Login_TruncatesLongUserAgents()
    {
        GivenUser();
        UserSession? added = null;
        _sessions.Setup(s => s.Add(It.IsAny<UserSession>())).Callback<UserSession>(s => added = s);

        await _service.LoginAsync(
            new LoginRequest { Email = "maria@example.com", Password = "s3nha-forte" }, null, new string('x', 600));

        Assert.Equal(512, added!.UserAgent!.Length);
    }

    // ---- Logout ----

    [Fact]
    public async Task Logout_RevokesTheSession_AndSaves()
    {
        var sessionId = Guid.NewGuid();

        var result = await _service.LogoutAsync(sessionId);

        Assert.True(result.IsSuccess);
        _sessions.Verify(s => s.RevokeAsync(sessionId, It.IsAny<CancellationToken>()), Times.Once);
        _sessions.Verify(s => s.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    // ---- IsSessionActive ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task IsSessionActive_ReturnsWhatTheRepositorySays(bool active)
    {
        var sessionId = Guid.NewGuid();
        _sessions.Setup(s => s.IsActiveAsync(sessionId, It.IsAny<CancellationToken>())).ReturnsAsync(active);

        Assert.Equal(active, await _service.IsSessionActiveAsync(sessionId));
    }
}
