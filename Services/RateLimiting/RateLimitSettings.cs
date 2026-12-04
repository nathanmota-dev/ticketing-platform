namespace ticketing_platform.Services.RateLimiting;

/// <summary>
/// The <c>RateLimiting</c> section of the configuration: one limit per policy in <see cref="RateLimitPolicies"/>.
/// Every field is optional. The limit per IP is the load balancer's job; these are a second limit, per user.
/// </summary>
public sealed class RateLimitSettings
{
    public const string SectionName = "RateLimiting";

    /// <summary>Reserves per user: a few tries a minute is plenty for a person, and stops scripts hammering the seats.</summary>
    public RateLimitPolicySettings Reserve { get; init; } = new() { PermitLimit = 5, WindowSeconds = 60 };

    /// <summary>
    /// Joins of the waiting queue per user. Joining again keeps the place, so a few a minute is plenty; polling the
    /// place isn't limited here (the limit per IP covers it).
    /// </summary>
    public RateLimitPolicySettings JoinQueue { get; init; } = new() { PermitLimit = 10, WindowSeconds = 60 };

    /// <summary>The limit of <paramref name="policy"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The policy isn't in <see cref="RateLimitPolicies"/>.</exception>
    public RateLimitPolicySettings Get(string policy) => policy switch
    {
        RateLimitPolicies.Reserve => Reserve,
        RateLimitPolicies.JoinQueue => JoinQueue,
        _ => throw new ArgumentOutOfRangeException(nameof(policy), policy, "Unknown rate limit policy.")
    };

    /// <summary>Whether every policy has a positive limit and window.</summary>
    public bool IsValid() => Reserve.IsValid() && JoinQueue.IsValid();
}

/// <summary>How many requests a user can make in each fixed window.</summary>
public sealed class RateLimitPolicySettings
{
    /// <summary>Requests allowed per window.</summary>
    public int PermitLimit { get; init; }

    /// <summary>Length of the window, in seconds.</summary>
    public int WindowSeconds { get; init; }

    public bool IsValid() => PermitLimit > 0 && WindowSeconds > 0;
}
