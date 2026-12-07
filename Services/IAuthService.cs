using ticketing_platform.Common;
using ticketing_platform.DTOs;

namespace ticketing_platform.Services;

/// <summary>
/// Account creation and login sessions. Doesn't touch HTTP: the controller turns a
/// <see cref="LoginResult"/> into the auth cookie.
/// </summary>
public interface IAuthService
{
    /// <summary>
    /// Creates an account with the chosen role, <c>customer</c> or <c>organizer</c>. Doesn't log in.
    /// Fails with <see cref="ErrorCode.EmailAlreadyInUse"/> or <see cref="ErrorCode.InvalidRoles"/> (any other role).
    /// </summary>
    Task<ServiceResult<UserResponse>> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Checks the credentials and opens a session. Fails with <see cref="ErrorCode.InvalidCredentials"/>,
    /// without saying whether the email or the password was wrong.
    /// </summary>
    /// <param name="ipAddress">Saved on the session for auditing.</param>
    /// <param name="userAgent">Saved on the session for auditing.</param>
    Task<ServiceResult<LoginResult>> LoginAsync(
        LoginRequest request, string? ipAddress, string? userAgent, CancellationToken cancellationToken = default);

    /// <summary>Revokes the session. Succeeds even when it was already revoked.</summary>
    Task<ServiceResult> LogoutAsync(Guid sessionId, CancellationToken cancellationToken = default);

    /// <summary>Checks whether the session can still be used. Runs on every authenticated request.</summary>
    Task<bool> IsSessionActiveAsync(Guid sessionId, CancellationToken cancellationToken = default);
}
