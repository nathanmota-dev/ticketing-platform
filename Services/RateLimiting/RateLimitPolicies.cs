namespace ticketing_platform.Services.RateLimiting;

/// <summary>
/// Names of the per-user rate limits, used by <see cref="Controllers.Filters.UserRateLimitAttribute"/> and as keys of
/// <see cref="RateLimitSettings"/>. Each one has its own counter, so hitting one limit doesn't block the other routes.
/// </summary>
public static class RateLimitPolicies
{
    /// <summary><c>POST /api/bookings</c>: reserving tickets.</summary>
    public const string Reserve = "reserve";

    /// <summary><c>POST /api/waiting-queue</c>: joining the waiting queue.</summary>
    public const string JoinQueue = "join-queue";
}
