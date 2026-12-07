using Microsoft.Extensions.Options;
using ticketing_platform.Common;
using ticketing_platform.DTOs;
using ticketing_platform.Models;
using ticketing_platform.Repositories;
using ticketing_platform.Services.Security;

namespace ticketing_platform.Services;

public sealed class AuthService(
    IUserService userService,
    IUserRepository userRepository,
    ISessionRepository sessionRepository,
    IPasswordHasher passwordHasher,
    IOptions<AuthSettings> authSettings,
    ILogger<AuthService> logger) : IAuthService
{
    /// <summary>
    /// BCrypt hash (work factor 12) checked when the email doesn't exist. Without it the response
    /// would come back much faster for unknown emails, which tells an attacker which emails exist.
    /// </summary>
    internal const string DummyPasswordHash = "$2a$12$FlvcXWsyhAh4b52h6ZJfMufncnG7dhd2oPfetNQSdg1UemOE5DJBW";

    public async Task<ServiceResult<UserResponse>> RegisterAsync(
        RegisterRequest request, CancellationToken cancellationToken = default)
    {
        // The request is already validated, but CreateAsync accepts any role: public sign-up must never create an admin.
        if (request.Role is not (Role.Names.Customer or Role.Names.Organizer))
        {
            return ServiceResult<UserResponse>.Failure(ErrorCode.InvalidRoles);
        }

        return await userService.CreateAsync(new CreateUserRequest
        {
            Name = request.Name,
            Email = request.Email,
            Password = request.Password,
            Roles = [request.Role]
        }, cancellationToken);
    }

    public async Task<ServiceResult<LoginResult>> LoginAsync(
        LoginRequest request, string? ipAddress, string? userAgent, CancellationToken cancellationToken = default)
    {
        var user = await userRepository.GetByEmailAsync(EmailNormalizer.Normalize(request.Email), cancellationToken);

        var passwordMatches = passwordHasher.Verify(request.Password, user?.PasswordHash ?? DummyPasswordHash);

        if (user is null || !passwordMatches)
        {
            logger.LogInformation("Failed login attempt");
            return ServiceResult<LoginResult>.Failure(ErrorCode.InvalidCredentials);
        }

        var now = DateTime.UtcNow;
        var session = new UserSession
        {
            UserId = user.Id,
            CreatedAt = now,
            ExpiresAt = now + authSettings.Value.SessionLifetime,
            IpAddress = Truncate(ipAddress, 45),
            UserAgent = Truncate(userAgent, 512)
        };

        sessionRepository.Add(session);
        await sessionRepository.SaveChangesAsync(cancellationToken);

        logger.LogInformation("User {UserId} logged in with session {SessionId}", user.Id, session.Id);

        return ServiceResult<LoginResult>.Success(new LoginResult
        {
            User = UserResponse.From(user),
            SessionId = session.Id,
            ExpiresAt = session.ExpiresAt
        });
    }

    public async Task<ServiceResult> LogoutAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        await sessionRepository.RevokeAsync(sessionId, cancellationToken);
        await sessionRepository.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Session {SessionId} logged out", sessionId);

        return ServiceResult.Success();
    }

    public Task<bool> IsSessionActiveAsync(Guid sessionId, CancellationToken cancellationToken = default) =>
        sessionRepository.IsActiveAsync(sessionId, cancellationToken);

    private static string? Truncate(string? value, int maxLength) =>
        value is null || value.Length <= maxLength ? value : value[..maxLength];
}
