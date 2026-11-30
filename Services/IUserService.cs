using ticketing_platform.Common;
using ticketing_platform.DTOs;

namespace ticketing_platform.Services;

/// <summary>
/// Business rules for managing users. Returns <see cref="ServiceResult"/> instead of throwing
/// for expected failures (not found, email in use, invalid roles, last admin).
/// </summary>
public interface IUserService
{
    /// <summary>Gets a user. Fails with <see cref="ErrorCode.UserNotFound"/>.</summary>
    Task<ServiceResult<UserResponse>> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Lists users one page at a time, ordered by name.</summary>
    Task<ServiceResult<PagedResponse<UserResponse>>> ListAsync(UserQuery query, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates a user. Fails with <see cref="ErrorCode.EmailAlreadyInUse"/> or <see cref="ErrorCode.InvalidRoles"/>.
    /// </summary>
    Task<ServiceResult<UserResponse>> CreateAsync(CreateUserRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces a user's name and email, and the password when one is given. Roles don't change.
    /// Fails with <see cref="ErrorCode.UserNotFound"/> or <see cref="ErrorCode.EmailAlreadyInUse"/>.
    /// Revokes every session of the user, so they have to log in again.
    /// </summary>
    Task<ServiceResult<UserResponse>> UpdateAsync(Guid id, UpdateUserRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces a user's roles. Fails with <see cref="ErrorCode.UserNotFound"/>, <see cref="ErrorCode.InvalidRoles"/>
    /// or <see cref="ErrorCode.LastAdmin"/> (it would remove the only admin).
    /// Revokes every session of the user, so they have to log in again.
    /// </summary>
    Task<ServiceResult<UserResponse>> UpdateRolesAsync(Guid id, UpdateUserRolesRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// The logged-in user changes their own name, email and password. Roles don't change.
    /// Fails with <see cref="ErrorCode.UserNotFound"/>, <see cref="ErrorCode.InvalidCurrentPassword"/>
    /// (new password without the right current one) or <see cref="ErrorCode.EmailAlreadyInUse"/>.
    /// Revokes every other session of the user and keeps <paramref name="currentSessionId"/>.
    /// </summary>
    Task<ServiceResult<UserResponse>> UpdateProfileAsync(
        Guid userId, Guid currentSessionId, UpdateProfileRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Soft deletes a user and revokes their sessions.
    /// Fails with <see cref="ErrorCode.UserNotFound"/> or <see cref="ErrorCode.LastAdmin"/> (it's the only admin).
    /// </summary>
    Task<ServiceResult> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
}
