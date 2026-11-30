using ticketing_platform.Common;
using ticketing_platform.DTOs;

namespace ticketing_platform.Services;

/// <summary>
/// Business rules for managing users. Returns <see cref="ServiceResult"/> instead of throwing
/// for expected failures (not found, email in use, invalid roles).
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
    /// Replaces a user's name, email and roles, and the password when one is given.
    /// Fails with <see cref="ErrorCode.UserNotFound"/>, <see cref="ErrorCode.EmailAlreadyInUse"/>
    /// or <see cref="ErrorCode.InvalidRoles"/>. Revokes every session of the user, so they have to log in again.
    /// </summary>
    Task<ServiceResult<UserResponse>> UpdateAsync(Guid id, UpdateUserRequest request, CancellationToken cancellationToken = default);

    /// <summary>Soft deletes a user and revokes their sessions. Fails with <see cref="ErrorCode.UserNotFound"/>.</summary>
    Task<ServiceResult> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
}
