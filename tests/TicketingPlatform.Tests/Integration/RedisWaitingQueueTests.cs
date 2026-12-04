using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using StackExchange.Redis;
using ticketing_platform.Common.Telemetry;
using ticketing_platform.Services.Locking;
using ticketing_platform.Services.WaitingQueue;
using TicketingPlatform.Tests.Common;

namespace TicketingPlatform.Tests.Integration;

/// <summary>
/// The waiting queue against a real Redis: the admission script (limit, order, expired passes, idle users, races),
/// the pass, extending and releasing it, and failing open. Each test uses its own key prefix, so the tests of the class
/// don't share a queue.
/// </summary>
public class RedisWaitingQueueTests(RedisFixture redis) : IClassFixture<RedisFixture>
{
    private const int Max = 2;
    private const int PassMinutes = 15;
    private const int IdleSeconds = 60;

    private DateTimeOffset _now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private readonly string _prefix = $"test-waiting-queue:{Guid.NewGuid()}:";
    private readonly TestMeterFactory _meterFactory = new();

    private RedisWaitingQueue CreateQueue(
        IConnectionMultiplexer? connection = null, int max = Max, int idleSeconds = IdleSeconds)
    {
        var time = new Mock<TimeProvider>();
        time.Setup(t => t.GetUtcNow()).Returns(() => _now);
        var settings = Options.Create(new WaitingQueueSettings
        {
            MaxActiveBuyers = max,
            PassMinutes = PassMinutes,
            IdleSeconds = idleSeconds,
            PollSeconds = 5
        });

        return new RedisWaitingQueue(
            connection ?? redis.Connection, settings, time.Object, new TicketingMetrics(_meterFactory),
            NullLogger<RedisWaitingQueue>.Instance, _prefix);
    }

    private static Guid[] Users(int count) => Enumerable.Range(0, count).Select(_ => Guid.NewGuid()).ToArray();

    private static async Task EnterAllAsync(RedisWaitingQueue queue, IEnumerable<Guid> users)
    {
        foreach (var user in users)
        {
            await queue.EnterAsync(user);
        }
    }

    [DockerFact]
    public async Task Enter_AdmitsAtOnce_WhileThereIsRoom()
    {
        using var admitted = new MetricCollector<long>(_meterFactory, TicketingMetrics.MeterName, "ticketing.waiting_queue.admitted");
        var queue = CreateQueue();
        var user = Guid.NewGuid();

        var entry = await queue.EnterAsync(user);

        Assert.Equal(WaitingQueueOutcome.Admitted, entry.Outcome);
        Assert.Equal(_now.UtcDateTime.AddMinutes(PassMinutes), entry.PassExpiresAt);
        Assert.True(await queue.HasPassAsync(user));
        Assert.Equal(1, admitted.GetMeasurementSnapshot().Sum(m => m.Value));
    }

    [DockerFact]
    public async Task Enter_QueuesInArrivalOrder_WhenFull()
    {
        var queue = CreateQueue();
        var users = Users(5);

        await EnterAllAsync(queue, users);

        for (var i = 2; i < users.Length; i++)
        {
            var entry = await queue.PollAsync(users[i]);
            Assert.Equal(WaitingQueueOutcome.Waiting, entry.Outcome);
            Assert.Equal(i - 1, entry.Position);
            Assert.Equal(3, entry.WaitingCount);
            Assert.False(await queue.HasPassAsync(users[i]));
        }
    }

    [DockerFact]
    public async Task Enter_Again_KeepsThePlace()
    {
        var queue = CreateQueue();
        var users = Users(4);
        await EnterAllAsync(queue, users);

        var again = await queue.EnterAsync(users[2]);

        Assert.Equal(1, again.Position);
        Assert.Equal(2, (await queue.PollAsync(users[3])).Position);
    }

    [DockerFact]
    public async Task Poll_AdmitsTheNextInLine_WhenAPassExpires()
    {
        // Long enough idle time that the waiting user isn't dropped while the passes run.
        var queue = CreateQueue(idleSeconds: 2 * PassMinutes * 60);
        var users = Users(3);
        await EnterAllAsync(queue, users);

        _now = _now.AddMinutes(PassMinutes).AddSeconds(-1);
        Assert.Equal(WaitingQueueOutcome.Waiting, (await queue.PollAsync(users[2])).Outcome);
        _now = _now.AddSeconds(2);

        var entry = await queue.PollAsync(users[2]);

        Assert.Equal(WaitingQueueOutcome.Admitted, entry.Outcome);
        Assert.False(await queue.HasPassAsync(users[0]));
    }

    [DockerFact]
    public async Task Poll_AdmitsTheNextInLine_WhenSomeoneReleases()
    {
        var queue = CreateQueue();
        var users = Users(4);
        await EnterAllAsync(queue, users);

        await queue.ReleaseAsync(users[0]);

        Assert.Equal(WaitingQueueOutcome.Admitted, (await queue.PollAsync(users[2])).Outcome);
        Assert.Equal(1, (await queue.PollAsync(users[3])).Position);
        Assert.False(await queue.HasPassAsync(users[0]));
    }

    [DockerFact]
    public async Task Poll_FindsOutAboutBeingAdmitted_ByAnotherUsersPoll()
    {
        var queue = CreateQueue();
        var users = Users(4);
        await EnterAllAsync(queue, users);
        await queue.ReleaseAsync(users[0]);

        // The last user's poll admits the first in line, who sees it on their own next call.
        await queue.PollAsync(users[3]);

        Assert.True(await queue.HasPassAsync(users[2]));
        Assert.Equal(WaitingQueueOutcome.Admitted, (await queue.PollAsync(users[2])).Outcome);
    }

    [DockerFact]
    public async Task Poll_DropsWaitingUsers_WhoStoppedPolling()
    {
        var queue = CreateQueue();
        var users = Users(4);
        await EnterAllAsync(queue, users);

        // Only the last user keeps polling past the idle timeout.
        _now = _now.AddSeconds(IdleSeconds - 10);
        await queue.PollAsync(users[3]);
        _now = _now.AddSeconds(11);

        var kept = await queue.PollAsync(users[3]);
        var dropped = await queue.PollAsync(users[2]);

        Assert.Equal(1, kept.Position);
        Assert.Equal(WaitingQueueOutcome.NotInQueue, dropped.Outcome);
    }

    [DockerFact]
    public async Task Poll_ReturnsNotInQueue_AndDoesNotJoin()
    {
        var queue = CreateQueue();
        var user = Guid.NewGuid();

        var entry = await queue.PollAsync(user);

        Assert.Equal(WaitingQueueOutcome.NotInQueue, entry.Outcome);
        Assert.Equal(WaitingQueueOutcome.NotInQueue, (await queue.PollAsync(user)).Outcome);
    }

    [DockerFact]
    public async Task Enter_NeverAdmitsMoreThanTheLimit_UnderConcurrentJoins()
    {
        const int max = 10;
        var queue = CreateQueue(max: max);
        var users = Users(200);

        var entries = await Task.WhenAll(users.Select(u => Task.Run(() => queue.EnterAsync(u))));

        Assert.Equal(max, entries.Count(e => e.Outcome == WaitingQueueOutcome.Admitted));
        var positions = entries.Where(e => e.Outcome == WaitingQueueOutcome.Waiting).Select(e => e.Position).Order();
        Assert.Equal(Enumerable.Range(1, users.Length - max).Select(p => (long)p), positions);
        Assert.Equal(max, await redis.Connection.GetDatabase().SortedSetLengthAsync(queue.ActiveKey));
    }

    [DockerFact]
    public async Task ExtendPass_OnlyMovesTheEndLater_AndNeedsAPass()
    {
        var queue = CreateQueue();
        var users = Users(3);
        await EnterAllAsync(queue, users);
        var db = redis.Connection.GetDatabase();
        var passEnd = _now.AddMinutes(PassMinutes).ToUnixTimeMilliseconds();

        await queue.ExtendPassAsync(users[0], _now.UtcDateTime.AddMinutes(PassMinutes + 5));
        await queue.ExtendPassAsync(users[1], _now.UtcDateTime.AddMinutes(1));
        await queue.ExtendPassAsync(users[2], _now.UtcDateTime.AddMinutes(PassMinutes + 5));

        Assert.Equal(_now.AddMinutes(PassMinutes + 5).ToUnixTimeMilliseconds(), await db.SortedSetScoreAsync(queue.ActiveKey, users[0].ToString()));
        Assert.Equal(passEnd, await db.SortedSetScoreAsync(queue.ActiveKey, users[1].ToString()));
        Assert.Null(await db.SortedSetScoreAsync(queue.ActiveKey, users[2].ToString()));
    }

    [DockerFact]
    public async Task EveryCall_FailsOpen_WhenRedisIsDown()
    {
        using var unavailable = new MetricCollector<long>(_meterFactory, TicketingMetrics.MeterName, "ticketing.waiting_queue.unavailable");
        // Nothing listens on this port: with FailFast, every command fails at once.
        var options = new RedisSettings { Host = "127.0.0.1", Port = 1 }.ToConfigurationOptions();
        await using var down = await ConnectionMultiplexer.ConnectAsync(options);
        var queue = CreateQueue(down);
        var user = Guid.NewGuid();

        Assert.Equal(WaitingQueueOutcome.Unavailable, (await queue.EnterAsync(user)).Outcome);
        Assert.Equal(WaitingQueueOutcome.Unavailable, (await queue.PollAsync(user)).Outcome);
        Assert.True(await queue.HasPassAsync(user));
        await queue.ExtendPassAsync(user, _now.UtcDateTime);
        await queue.ReleaseAsync(user);

        Assert.Equal(5, unavailable.GetMeasurementSnapshot().Sum(m => m.Value));
    }
}
