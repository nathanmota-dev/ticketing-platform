using Microsoft.Extensions.Options;
using StackExchange.Redis;
using ticketing_platform.Common.Telemetry;

namespace ticketing_platform.Services.WaitingQueue;

/// <summary>
/// The waiting queue in Redis, in three sorted sets and a counter (see <c>Docs/fila-virtual.md</c>):
/// <list type="bullet">
/// <item><c>waiting-queue:active</c>: users with a pass, scored by the pass's end (Unix ms).</item>
/// <item><c>waiting-queue:waiting</c>: users waiting, scored by their arrival number, so the rank is the place.</item>
/// <item><c>waiting-queue:seen</c>: users waiting, scored by their last poll, to drop who closed the page.</item>
/// <item><c>waiting-queue:seq</c>: the arrival counter.</item>
/// </list>
/// Admission (clean up, count the free places, admit the next users) is one Lua script, so two instances never admit
/// past the limit. Like the ticket lock, the script touches several keys and needs a single Redis node. Every call fails
/// open: Redis down, the reserve goes on and PostgreSQL still decides.
/// </summary>
public sealed class RedisWaitingQueue(
    IConnectionMultiplexer redis,
    IOptions<WaitingQueueSettings> settings,
    TimeProvider timeProvider,
    TicketingMetrics metrics,
    ILogger<RedisWaitingQueue> logger,
    string keyPrefix = RedisWaitingQueue.DefaultKeyPrefix) : IWaitingQueue
{
    public const string DefaultKeyPrefix = "waiting-queue:";

    // How many idle users one call drops at most, so a burst of closed pages doesn't make one call slow. The rest go
    // on the next calls.
    private const int IdleCleanupBatch = 1000;

    // KEYS: active, waiting, seen, seq. ARGV: user, now (ms), max active, pass (ms), idle (ms), join (1 or 0),
    // most idle users to drop.
    // Returns { outcome, pass end (ms), position, waiting count, admitted now, joined now }, where outcome is
    // 0 not in the queue, 1 admitted, 2 waiting.
    private const string EnterOrPollScript =
        """
        local user = ARGV[1]
        local now = tonumber(ARGV[2])
        local max = tonumber(ARGV[3])
        local pass = tonumber(ARGV[4])
        local idle = tonumber(ARGV[5])

        -- Expired passes give back their place.
        redis.call('ZREMRANGEBYSCORE', KEYS[1], '-inf', now)

        -- Waiting users who stopped polling lose theirs.
        local gone = redis.call('ZRANGEBYSCORE', KEYS[3], '-inf', now - idle, 'LIMIT', 0, tonumber(ARGV[7]))
        for _, member in ipairs(gone) do
            redis.call('ZREM', KEYS[2], member)
            redis.call('ZREM', KEYS[3], member)
        end

        local expiry = redis.call('ZSCORE', KEYS[1], user)
        if expiry then
            return { 1, tonumber(expiry), 0, redis.call('ZCARD', KEYS[2]), 0, 0 }
        end

        local joined = 0
        if not redis.call('ZSCORE', KEYS[2], user) then
            if ARGV[6] ~= '1' then
                return { 0, 0, 0, redis.call('ZCARD', KEYS[2]), 0, 0 }
            end
            redis.call('ZADD', KEYS[2], redis.call('INCR', KEYS[4]), user)
            joined = 1
        end
        redis.call('ZADD', KEYS[3], now, user)

        -- Admit the first users in line while there's room.
        local admitted = 0
        local free = max - redis.call('ZCARD', KEYS[1])
        if free > 0 then
            for _, member in ipairs(redis.call('ZRANGE', KEYS[2], 0, free - 1)) do
                redis.call('ZADD', KEYS[1], now + pass, member)
                redis.call('ZREM', KEYS[2], member)
                redis.call('ZREM', KEYS[3], member)
                admitted = admitted + 1
            end
        end

        local waiting = redis.call('ZCARD', KEYS[2])
        expiry = redis.call('ZSCORE', KEYS[1], user)
        if expiry then
            return { 1, tonumber(expiry), 0, waiting, admitted, joined }
        end
        return { 2, 0, redis.call('ZRANK', KEYS[2], user) + 1, waiting, admitted, joined }
        """;

    public RedisKey ActiveKey => keyPrefix + "active";

    public RedisKey WaitingKey => keyPrefix + "waiting";

    public RedisKey SeenKey => keyPrefix + "seen";

    public RedisKey SequenceKey => keyPrefix + "seq";

    public Task<WaitingQueueEntry> EnterAsync(Guid userId) => RunAsync(userId, join: true);

    public Task<WaitingQueueEntry> PollAsync(Guid userId) => RunAsync(userId, join: false);

    public async Task<bool> HasPassAsync(Guid userId)
    {
        try
        {
            var expiry = await redis.GetDatabase().SortedSetScoreAsync(ActiveKey, userId.ToString());
            return expiry is { } ms && ms > NowMs();
        }
        catch (Exception ex) when (ex is RedisException or RedisTimeoutException)
        {
            Unavailable(ex, "check the pass", userId);
            return true;
        }
    }

    public async Task ExtendPassAsync(Guid userId, DateTime until)
    {
        try
        {
            // XX: only a pass that exists; GT: never shortens it.
            await redis.GetDatabase().SortedSetAddAsync(
                ActiveKey, userId.ToString(), ToMs(until), SortedSetWhen.Exists | SortedSetWhen.GreaterThan);
        }
        catch (Exception ex) when (ex is RedisException or RedisTimeoutException)
        {
            Unavailable(ex, "extend the pass", userId);
        }
    }

    public async Task ReleaseAsync(Guid userId)
    {
        var member = userId.ToString();
        try
        {
            var batch = redis.GetDatabase().CreateBatch();
            var removals = new[] { ActiveKey, WaitingKey, SeenKey }
                .Select(key => batch.SortedSetRemoveAsync(key, member))
                .ToArray();
            batch.Execute();
            await Task.WhenAll(removals);
        }
        catch (Exception ex) when (ex is RedisException or RedisTimeoutException)
        {
            Unavailable(ex, "release the place", userId);
        }
    }

    private async Task<WaitingQueueEntry> RunAsync(Guid userId, bool join)
    {
        var options = settings.Value;
        try
        {
            var result = (RedisResult[])(await redis.GetDatabase().ScriptEvaluateAsync(
                EnterOrPollScript,
                [ActiveKey, WaitingKey, SeenKey, SequenceKey],
                [
                    userId.ToString(),
                    NowMs(),
                    options.MaxActiveBuyers,
                    (long)options.PassDuration.TotalMilliseconds,
                    (long)options.IdleTimeout.TotalMilliseconds,
                    join ? 1 : 0,
                    IdleCleanupBatch
                ]))!;

            var admittedNow = (long)result[4];
            if (admittedNow > 0)
            {
                metrics.WaitingQueueAdmitted(admittedNow);
            }

            if ((long)result[5] == 1)
            {
                metrics.WaitingQueueJoined();
            }

            var waitingCount = (long)result[3];
            return (long)result[0] switch
            {
                1 => new WaitingQueueEntry(WaitingQueueOutcome.Admitted, FromMs((long)result[1]), 0, waitingCount),
                2 => new WaitingQueueEntry(WaitingQueueOutcome.Waiting, null, (long)result[2], waitingCount),
                _ => new WaitingQueueEntry(WaitingQueueOutcome.NotInQueue, null, 0, waitingCount)
            };
        }
        catch (Exception ex) when (ex is RedisException or RedisTimeoutException)
        {
            Unavailable(ex, join ? "join the queue" : "poll the queue", userId);
            return WaitingQueueEntry.Unavailable;
        }
    }

    private void Unavailable(Exception ex, string action, Guid userId)
    {
        metrics.WaitingQueueUnavailable();
        logger.LogWarning(ex, "Waiting queue unavailable to {Action} of user {UserId}; the request goes on", action, userId);
    }

    private long NowMs() => timeProvider.GetUtcNow().ToUnixTimeMilliseconds();

    private static long ToMs(DateTime utc) =>
        new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();

    private static DateTime FromMs(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;
}
