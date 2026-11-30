using ticketing_platform.Common;
using ticketing_platform.DTOs;
using ticketing_platform.Models;
using ticketing_platform.Repositories;
using ticketing_platform.Services.Security;

namespace ticketing_platform.Services;

public sealed class UserService(
    IUserRepository userRepository,
    IRoleRepository roleRepository,
    ISessionRepository sessionRepository,
    IPasswordHasher passwordHasher,
    ILogger<UserService> logger) : IUserService
{
    public async Task<ServiceResult<UserResponse>> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var user = await userRepository.GetByIdAsync(id, cancellationToken);

        return user is null
            ? ServiceResult<UserResponse>.Failure(ErrorCode.UserNotFound)
            : ServiceResult<UserResponse>.Success(UserResponse.From(user));
    }

    public async Task<ServiceResult<PagedResponse<UserResponse>>> ListAsync(
        UserQuery query, CancellationToken cancellationToken = default)
    {
        var skip = (query.Page - 1) * query.PageSize;
        var (users, total) = await userRepository.ListAsync(query.Search, skip, query.PageSize, cancellationToken);

        return ServiceResult<PagedResponse<UserResponse>>.Success(new PagedResponse<UserResponse>
        {
            Items = users.Select(UserResponse.From).ToList(),
            Page = query.Page,
            PageSize = query.PageSize,
            Total = total
        });
    }

    public async Task<ServiceResult<UserResponse>> CreateAsync(
        CreateUserRequest request, CancellationToken cancellationToken = default)
    {
        var email = EmailNormalizer.Normalize(request.Email);

        if (await userRepository.EmailExistsAsync(email, cancellationToken: cancellationToken))
        {
            return ServiceResult<UserResponse>.Failure(ErrorCode.EmailAlreadyInUse);
        }

        var roles = await ResolveRolesAsync(request.Roles, cancellationToken);
        if (roles is null)
        {
            return ServiceResult<UserResponse>.Failure(ErrorCode.InvalidRoles);
        }

        var user = new User
        {
            Name = request.Name.Trim(),
            Email = email,
            PasswordHash = passwordHasher.Hash(request.Password),
            Roles = roles.ToList()
        };

        userRepository.Add(user);
        await userRepository.SaveChangesAsync(cancellationToken);

        logger.LogInformation("User {UserId} created", user.Id);

        return ServiceResult<UserResponse>.Success(UserResponse.From(user));
    }

    public async Task<ServiceResult<UserResponse>> UpdateAsync(
        Guid id, UpdateUserRequest request, CancellationToken cancellationToken = default)
    {
        var user = await userRepository.GetByIdAsync(id, cancellationToken);
        if (user is null)
        {
            return ServiceResult<UserResponse>.Failure(ErrorCode.UserNotFound);
        }

        var error = await ApplyProfileAsync(user, request.Name, request.Email, request.Password, cancellationToken);
        if (error is not null)
        {
            return ServiceResult<UserResponse>.Failure(error.Value);
        }

        // The cookie holds the old email, so the user has to log in again.
        await sessionRepository.RevokeAllForUserAsync(user.Id, cancellationToken);

        await userRepository.SaveChangesAsync(cancellationToken);

        logger.LogInformation("User {UserId} updated", user.Id);

        return ServiceResult<UserResponse>.Success(UserResponse.From(user));
    }

    public async Task<ServiceResult<UserResponse>> UpdateRolesAsync(
        Guid id, UpdateUserRolesRequest request, CancellationToken cancellationToken = default)
    {
        var user = await userRepository.GetByIdAsync(id, cancellationToken);
        if (user is null)
        {
            return ServiceResult<UserResponse>.Failure(ErrorCode.UserNotFound);
        }

        var roles = await ResolveRolesAsync(request.Roles, cancellationToken);
        if (roles is null)
        {
            return ServiceResult<UserResponse>.Failure(ErrorCode.InvalidRoles);
        }

        var losesAdmin = roles.All(r => r.Name != Role.Names.Admin);
        if (losesAdmin && await IsLastAdminAsync(user, cancellationToken))
        {
            return ServiceResult<UserResponse>.Failure(ErrorCode.LastAdmin);
        }

        // EF Core works out which rows of user_roles to insert and delete from the difference.
        user.Roles.Clear();
        foreach (var role in roles)
        {
            user.Roles.Add(role);
        }

        userRepository.MarkUpdated(user);

        // The cookie holds the old roles, so the user has to log in again.
        await sessionRepository.RevokeAllForUserAsync(user.Id, cancellationToken);

        await userRepository.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Roles of user {UserId} updated", user.Id);

        return ServiceResult<UserResponse>.Success(UserResponse.From(user));
    }

    public async Task<ServiceResult<UserResponse>> UpdateProfileAsync(
        Guid userId, Guid currentSessionId, UpdateProfileRequest request, CancellationToken cancellationToken = default)
    {
        var user = await userRepository.GetByIdAsync(userId, cancellationToken);
        if (user is null)
        {
            return ServiceResult<UserResponse>.Failure(ErrorCode.UserNotFound);
        }

        // Someone holding a stolen cookie must not be able to take over the account by changing the password.
        if (request.Password is not null &&
            (request.CurrentPassword is null || !passwordHasher.Verify(request.CurrentPassword, user.PasswordHash)))
        {
            return ServiceResult<UserResponse>.Failure(ErrorCode.InvalidCurrentPassword);
        }

        var error = await ApplyProfileAsync(user, request.Name, request.Email, request.Password, cancellationToken);
        if (error is not null)
        {
            return ServiceResult<UserResponse>.Failure(error.Value);
        }

        // The other devices have to log in again. The current session stays, and the controller
        // re-issues its cookie with the new data.
        await sessionRepository.RevokeOthersForUserAsync(user.Id, currentSessionId, cancellationToken);

        await userRepository.SaveChangesAsync(cancellationToken);

        logger.LogInformation("User {UserId} updated their profile", user.Id);

        return ServiceResult<UserResponse>.Success(UserResponse.From(user));
    }

    public async Task<ServiceResult> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var user = await userRepository.GetByIdAsync(id, cancellationToken);
        if (user is null)
        {
            return ServiceResult.Failure(ErrorCode.UserNotFound);
        }

        if (await IsLastAdminAsync(user, cancellationToken))
        {
            return ServiceResult.Failure(ErrorCode.LastAdmin);
        }

        user.IsDeleted = true;
        await sessionRepository.RevokeAllForUserAsync(user.Id, cancellationToken);
        await userRepository.SaveChangesAsync(cancellationToken);

        logger.LogInformation("User {UserId} deleted", user.Id);

        return ServiceResult.Success();
    }

    /// <summary>
    /// Sets name, email and, when given, the password. Doesn't save.
    /// Returns <see cref="ErrorCode.EmailAlreadyInUse"/> when another user has the email.
    /// </summary>
    private async Task<ErrorCode?> ApplyProfileAsync(
        User user, string name, string email, string? password, CancellationToken cancellationToken)
    {
        var normalizedEmail = EmailNormalizer.Normalize(email);

        if (await userRepository.EmailExistsAsync(normalizedEmail, exceptUserId: user.Id, cancellationToken))
        {
            return ErrorCode.EmailAlreadyInUse;
        }

        user.Name = name.Trim();
        user.Email = normalizedEmail;

        if (password is not null)
        {
            user.PasswordHash = passwordHasher.Hash(password);
        }

        userRepository.MarkUpdated(user);

        return null;
    }

    /// <summary>
    /// Whether <paramref name="user"/> is the only admin left. Not safe against two admins
    /// removing each other at the same time; that race is accepted for now.
    /// </summary>
    private async Task<bool> IsLastAdminAsync(User user, CancellationToken cancellationToken) =>
        user.Roles.Any(r => r.Name == Role.Names.Admin) &&
        await userRepository.CountWithRoleAsync(Role.Names.Admin, cancellationToken) <= 1;

    /// <summary>
    /// Loads the roles with the given names. Returns null when any name doesn't exist.
    /// </summary>
    private async Task<IReadOnlyList<Role>?> ResolveRolesAsync(
        IReadOnlyList<string?> names, CancellationToken cancellationToken)
    {
        if (names.Any(string.IsNullOrWhiteSpace))
        {
            return null;
        }

        var requested = names
            .Select(n => n!.Trim().ToLowerInvariant())
            .Distinct()
            .ToList();

        var roles = await roleRepository.GetByNamesAsync(requested, cancellationToken);

        return roles.Count == requested.Count ? roles : null;
    }
}
