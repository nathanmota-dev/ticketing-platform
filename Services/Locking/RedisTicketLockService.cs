using StackExchange.Redis;
using ticketing_platform.Common.Telemetry;

namespace ticketing_platform.Services.Locking;

/// <summary>
/// The ticket lock in Redis: one key <c>ticket-lock:{ticketId}</c> per ticket, holding <c>{userId}:{bookingId}</c>,
/// that expires with the hold. Both scripts run atomically in Redis, so two reserves never lock the same ticket.
/// The scripts touch several keys at once, which needs a single Redis node (in a cluster they'd need a hash tag).
/// </summary>
public sealed class RedisTicketLockService(
    IConnectionMultiplexer redis,
    TicketingMetrics metrics,
    ILogger<RedisTicketLockService> logger) : ITicketLockService
{
    public const string KeyPrefix = "ticket-lock:";

    // All or nothing: when any ticket is locked, nothing is written.
    private const string AcquireScript =
        """
        for _, key in ipairs(KEYS) do
            if redis.call('EXISTS', key) == 1 then
                return 0
            end
        end
        for _, key in ipairs(KEYS) do
            redis.call('SET', key, ARGV[1], 'PX', ARGV[2])
        end
        return 1
        """;

    // Compare and delete: a lock that expired and was taken by another booking isn't ours to remove.
    private const string ReleaseScript =
        """
        local released = 0
        for _, key in ipairs(KEYS) do
            if redis.call('GET', key) == ARGV[1] then
                redis.call('DEL', key)
                released = released + 1
            end
        end
        return released
        """;

    public static RedisKey KeyFor(Guid ticketId) => KeyPrefix + ticketId;

    public async Task<TicketLockResult> TryAcquireAsync(
        IReadOnlyCollection<Guid> ticketIds, TicketLockOwner booking, TimeSpan ttl)
    {
        if (ticketIds.Count == 0)
        {
            return TicketLockResult.Acquired;
        }

        try
        {
            var acquired = await redis.GetDatabase().ScriptEvaluateAsync(
                AcquireScript,
                Keys(ticketIds),
                [booking.ToString(), (long)ttl.TotalMilliseconds]);

            if ((int)acquired == 1)
            {
                return TicketLockResult.Acquired;
            }

            metrics.TicketLockConflict();
            return TicketLockResult.Taken;
        }
        catch (Exception ex) when (ex is RedisException or RedisTimeoutException)
        {
            metrics.TicketLockUnavailable();
            logger.LogWarning(ex, "Ticket lock unavailable for booking {BookingId}; the database alone decides", booking.BookingId);
            return TicketLockResult.Unavailable;
        }
    }

    public async Task ReleaseAsync(IReadOnlyCollection<Guid> ticketIds, TicketLockOwner booking)
    {
        if (ticketIds.Count == 0)
        {
            return;
        }

        try
        {
            await redis.GetDatabase().ScriptEvaluateAsync(ReleaseScript, Keys(ticketIds), [booking.ToString()]);
        }
        catch (Exception ex) when (ex is RedisException or RedisTimeoutException)
        {
            metrics.TicketLockUnavailable();
            logger.LogWarning(ex, "Couldn't release the ticket lock of booking {BookingId}; its TTL will", booking.BookingId);
        }
    }

    private static RedisKey[] Keys(IReadOnlyCollection<Guid> ticketIds) => ticketIds.Distinct().Select(KeyFor).ToArray();
}
