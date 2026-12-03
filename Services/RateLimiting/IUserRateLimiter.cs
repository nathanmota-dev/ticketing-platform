namespace ticketing_platform.Services.RateLimiting;

/// <summary>What the rate limiter decided about one request.</summary>
public enum RateLimitOutcome
{
    /// <summary>Within the limit; the request goes on.</summary>
    Allowed,

    /// <summary>Over the limit; the request is refused until the window ends.</summary>
    Limited,

    /// <summary>The counter store couldn't be reached. The request goes on (fail open).</summary>
    Unavailable
}

/// <summary>The decision and, when <see cref="RateLimitOutcome.Limited"/>, how long until the next window.</summary>
public sealed record RateLimitResult(RateLimitOutcome Outcome, TimeSpan RetryAfter)
{
    public static readonly RateLimitResult Allowed = new(RateLimitOutcome.Allowed, TimeSpan.Zero);

    public static readonly RateLimitResult Unavailable = new(RateLimitOutcome.Unavailable, TimeSpan.Zero);

    public static RateLimitResult Limited(TimeSpan retryAfter) => new(RateLimitOutcome.Limited, retryAfter);
}

/// <summary>
/// Limits how often one user calls a sensitive route (reserve, and joining the waiting queue when it exists). The
/// counters are shared by every instance of the API, so the limit holds however many instances run.
/// </summary>
public interface IUserRateLimiter
{
    /// <summary>
    /// Counts one request of <paramref name="userId"/> against <paramref name="policy"/>. Never throws for the counter
    /// store being down: answers <see cref="RateLimitResult.Unavailable"/>.
    /// </summary>
    Task<RateLimitResult> TryAcquireAsync(string policy, Guid userId);
}
