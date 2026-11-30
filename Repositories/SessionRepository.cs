using Microsoft.EntityFrameworkCore;
using ticketing_platform.Data;
using ticketing_platform.Models;

namespace ticketing_platform.Repositories;

public sealed class SessionRepository(AppDbContext dbContext) : ISessionRepository
{
    public Task<bool> IsActiveAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;

        return dbContext.UserSessions.AnyAsync(
            s => s.Id == sessionId && s.RevokedAt == null && s.ExpiresAt > now,
            cancellationToken);
    }

    public void Add(UserSession session) => dbContext.UserSessions.Add(session);

    public async Task RevokeAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        var session = await dbContext.UserSessions
            .FirstOrDefaultAsync(s => s.Id == sessionId && s.RevokedAt == null, cancellationToken);

        if (session is not null)
        {
            session.RevokedAt = DateTime.UtcNow;
        }
    }

    public Task RevokeAllForUserAsync(Guid userId, CancellationToken cancellationToken = default) =>
        RevokeForUserAsync(userId, keepSessionId: null, cancellationToken);

    public Task RevokeOthersForUserAsync(Guid userId, Guid keepSessionId, CancellationToken cancellationToken = default) =>
        RevokeForUserAsync(userId, keepSessionId, cancellationToken);

    private async Task RevokeForUserAsync(Guid userId, Guid? keepSessionId, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;

        var sessions = await dbContext.UserSessions
            .Where(s => s.UserId == userId && s.RevokedAt == null && s.ExpiresAt > now)
            .Where(s => keepSessionId == null || s.Id != keepSessionId)
            .ToListAsync(cancellationToken);

        foreach (var session in sessions)
        {
            session.RevokedAt = now;
        }
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        dbContext.SaveChangesAsync(cancellationToken);
}
