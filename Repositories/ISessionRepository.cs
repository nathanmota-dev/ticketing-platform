using ticketing_platform.Models;

namespace ticketing_platform.Repositories;

/// <summary>
/// Data access for <see cref="UserSession"/>. Writes are only persisted after <see cref="SaveChangesAsync"/>.
/// The DbContext is shared within a request, so revoking sessions and changing the user are
/// saved together by a single SaveChanges.
/// </summary>
public interface ISessionRepository
{
    /// <summary>
    /// Checks whether the session exists, isn't revoked, isn't expired and belongs to a user that isn't deleted.
    /// </summary>
    Task<bool> IsActiveAsync(Guid sessionId, CancellationToken cancellationToken = default);

    void Add(UserSession session);

    /// <summary>Marks the session as revoked. Does nothing when it doesn't exist or is already revoked.</summary>
    Task RevokeAsync(Guid sessionId, CancellationToken cancellationToken = default);

    /// <summary>Marks every active session of the user as revoked.</summary>
    Task RevokeAllForUserAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Marks every active session of the user as revoked, except <paramref name="keepSessionId"/>.</summary>
    Task RevokeOthersForUserAsync(Guid userId, Guid keepSessionId, CancellationToken cancellationToken = default);

    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}
