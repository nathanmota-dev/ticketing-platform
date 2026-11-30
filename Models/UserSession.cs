namespace ticketing_platform.Models;

/// <summary>
/// A login session. Maps the <c>user_sessions</c> table. The auth cookie only carries the session id,
/// and every request checks this row, so revoking it logs the user out right away.
/// </summary>
public class UserSession
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid UserId { get; set; }

    public User User { get; set; } = null!;

    public DateTime CreatedAt { get; set; }

    /// <summary>Absolute expiration. The session is never extended.</summary>
    public DateTime ExpiresAt { get; set; }

    /// <summary>When the session was ended by logout or by a change to the user. Null while it's valid.</summary>
    public DateTime? RevokedAt { get; set; }

    /// <summary>IP address of the login request.</summary>
    public string? IpAddress { get; set; }

    /// <summary>User-Agent header of the login request.</summary>
    public string? UserAgent { get; set; }
}
