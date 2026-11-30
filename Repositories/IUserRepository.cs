using ticketing_platform.Models;

namespace ticketing_platform.Repositories;

/// <summary>
/// Data access for <see cref="User"/>. Deleted users are never returned.
/// Writes are only persisted after <see cref="SaveChangesAsync"/>.
/// </summary>
public interface IUserRepository
{
    /// <summary>Gets a user with their roles, or null if it doesn't exist.</summary>
    Task<User?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Gets a user with their roles by email, or null if it doesn't exist.</summary>
    /// <param name="email">Already normalized (trimmed and lowercase).</param>
    Task<User?> GetByEmailAsync(string email, CancellationToken cancellationToken = default);

    /// <summary>Gets one page of users with their roles, ordered by name.</summary>
    /// <param name="search">Partial, case-insensitive match on name or email. Null or empty returns all.</param>
    Task<(IReadOnlyList<User> Items, int Total)> ListAsync(
        string? search, int skip, int take, CancellationToken cancellationToken = default);

    /// <summary>Checks whether another user already uses <paramref name="email"/>.</summary>
    /// <param name="exceptUserId">A user to ignore, so an update can keep its own email.</param>
    Task<bool> EmailExistsAsync(string email, Guid? exceptUserId = null, CancellationToken cancellationToken = default);

    /// <summary>Counts the users that have the role. Deleted users don't count.</summary>
    Task<int> CountWithRoleAsync(string roleName, CancellationToken cancellationToken = default);

    void Add(User user);

    /// <summary>
    /// Marks the user as changed so its <c>UpdatedAt</c> is refreshed on save, even when
    /// only its roles changed (that only touches <c>user_roles</c>).
    /// </summary>
    void MarkUpdated(User user);

    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}
