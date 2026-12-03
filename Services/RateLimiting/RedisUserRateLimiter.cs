using Microsoft.Extensions.Options;
using StackExchange.Redis;
using ticketing_platform.Common.Telemetry;

namespace ticketing_platform.Services.RateLimiting;

/// <summary>
/// Fixed window counters in Redis: one key <c>rate-limit:{policy}:{userId}:{window}</c> per user and window, where
/// <c>window</c> is the number of the window since the Unix epoch. <c>INCR</c> is atomic, so two instances counting at
/// the same time never lose a request, and no script is needed. The key changes every window, so the TTL only cleans
/// up old keys. Both commands go in one batch (one round trip).
/// </summary>
public sealed class RedisUserRateLimiter(
    IConnectionMultiplexer redis,
    IOptions<RateLimitSettings> settings,
    TimeProvider timeProvider,
    TicketingMetrics metrics,
    ILogger<RedisUserRateLimiter> logger) : IUserRateLimiter
{
    public const string KeyPrefix = "rate-limit:";

    public static RedisKey KeyFor(string policy, Guid userId, long window) => $"{KeyPrefix}{policy}:{userId}:{window}";

    public async Task<RateLimitResult> TryAcquireAsync(string policy, Guid userId)
    {
        var limit = settings.Value.Get(policy);
        var now = timeProvider.GetUtcNow();
        var window = now.ToUnixTimeSeconds() / limit.WindowSeconds;
        var key = KeyFor(policy, userId, window);

        try
        {
            var batch = redis.GetDatabase().CreateBatch();
            var increment = batch.StringIncrementAsync(key);
            var expire = batch.KeyExpireAsync(key, TimeSpan.FromSeconds(limit.WindowSeconds));
            batch.Execute();
            await Task.WhenAll(increment, expire);

            if (increment.Result <= limit.PermitLimit)
            {
                return RateLimitResult.Allowed;
            }

            metrics.RateLimitRejected(policy);
            var windowEnd = DateTimeOffset.FromUnixTimeSeconds((window + 1) * limit.WindowSeconds);
            return RateLimitResult.Limited(windowEnd - now);
        }
        catch (Exception ex) when (ex is RedisException or RedisTimeoutException)
        {
            metrics.RateLimitUnavailable();
            logger.LogWarning(ex, "Rate limit {Policy} unavailable for user {UserId}; the request goes on", policy, userId);
            return RateLimitResult.Unavailable;
        }
    }
}
