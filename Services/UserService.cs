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

        var email = EmailNormalizer.Normalize(request.Email);

        if (await userRepository.EmailExistsAsync(email, exceptUserId: id, cancellationToken))
        {
            return ServiceResult<UserResponse>.Failure(ErrorCode.EmailAlreadyInUse);
        }

        var roles = await ResolveRolesAsync(request.Roles, cancellationToken);
        if (roles is null)
        {
            return ServiceResult<UserResponse>.Failure(ErrorCode.InvalidRoles);
        }

        user.Name = request.Name.Trim();
        user.Email = email;

        if (request.Password is not null)
        {
            user.PasswordHash = passwordHasher.Hash(request.Password);
        }

        // EF Core works out which rows of user_roles to insert and delete from the difference.
        user.Roles.Clear();
        foreach (var role in roles)
        {
            user.Roles.Add(role);
        }

        userRepository.MarkUpdated(user);

        // The cookie holds the old roles and email, so the user has to log in again.
        await sessionRepository.RevokeAllForUserAsync(user.Id, cancellationToken);

        await userRepository.SaveChangesAsync(cancellationToken);

        logger.LogInformation("User {UserId} updated", user.Id);

        return ServiceResult<UserResponse>.Success(UserResponse.From(user));
    }

    public async Task<ServiceResult> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var user = await userRepository.GetByIdAsync(id, cancellationToken);
        if (user is null)
        {
            return ServiceResult.Failure(ErrorCode.UserNotFound);
        }

        user.IsDeleted = true;
        await sessionRepository.RevokeAllForUserAsync(user.Id, cancellationToken);
        await userRepository.SaveChangesAsync(cancellationToken);

        logger.LogInformation("User {UserId} deleted", user.Id);

        return ServiceResult.Success();
    }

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
