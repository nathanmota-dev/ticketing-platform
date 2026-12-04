using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;
using ticketing_platform.Common.Telemetry;
using ticketing_platform.Services.Locking;
using TicketingPlatform.Tests.Common;

namespace TicketingPlatform.Tests.Integration;

/// <summary>The Lua scripts of the ticket lock against a real Redis: all or nothing, TTL, and only the owner releases.</summary>
public class RedisTicketLockServiceTests(RedisFixture redis) : IClassFixture<RedisFixture>, IDisposable
{
    private static readonly TimeSpan Hold = TimeSpan.FromMinutes(10);

    private readonly TestMeterFactory _meterFactory = new();

    public void Dispose() => _meterFactory.Dispose();

    private RedisTicketLockService CreateService(IConnectionMultiplexer? connection = null) =>
        new(connection ?? redis.Connection, new TicketingMetrics(_meterFactory), NullLogger<RedisTicketLockService>.Instance);

    private static TicketLockOwner NewOwner() => new(Guid.NewGuid(), Guid.NewGuid());

    private IDatabase Db => redis.Connection.GetDatabase();

    // ---- TryAcquire ----

    [DockerFact]
    public async Task TryAcquire_LocksEveryTicket_WithTheOwnerAndTheTtl()
    {
        var tickets = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var owner = NewOwner();

        var result = await CreateService().TryAcquireAsync(tickets, owner, Hold);

        Assert.Equal(TicketLockResult.Acquired, result);
        foreach (var ticket in tickets)
        {
            var key = RedisTicketLockService.KeyFor(ticket);
            Assert.Equal($"{owner.UserId}:{owner.BookingId}", (string?)await Db.StringGetAsync(key));
            var ttl = await Db.KeyTimeToLiveAsync(key);
            Assert.InRange(ttl!.Value, Hold - TimeSpan.FromSeconds(5), Hold);
        }
    }

    [DockerFact]
    public async Task TryAcquire_IsAllOrNothing_WhenOneTicketIsTaken()
    {
        var (free, taken) = (Guid.NewGuid(), Guid.NewGuid());
        var service = CreateService();
        await service.TryAcquireAsync([taken], NewOwner(), Hold);
        using var conflicts = new MetricCollector<long>(_meterFactory, TicketingMetrics.MeterName, "ticketing.ticket_lock.conflicts");

        var result = await service.TryAcquireAsync([free, taken], NewOwner(), Hold);

        Assert.Equal(TicketLockResult.Taken, result);
        Assert.False(await Db.KeyExistsAsync(RedisTicketLockService.KeyFor(free)));
        Assert.Equal(1, conflicts.GetMeasurementSnapshot().Sum(m => m.Value));
    }

    [DockerFact]
    public async Task TryAcquire_GivesTheTicketToExactlyOne_OfManyAtOnce()
    {
        var ticket = Guid.NewGuid();
        var service = CreateService();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var attempts = Enumerable.Range(0, 50)
            .Select(_ => Task.Run(async () =>
            {
                await start.Task;
                return await service.TryAcquireAsync([ticket], NewOwner(), Hold);
            }))
            .ToList();
        start.SetResult();
        var results = await Task.WhenAll(attempts);

        Assert.Single(results, r => r == TicketLockResult.Acquired);
        Assert.Equal(49, results.Count(r => r == TicketLockResult.Taken));
    }

    [Fact]
    public async Task TryAcquire_AnswersUnavailable_WhenRedisIsDown()
    {
        // Nothing listens on port 1; the same options as the API, so this also checks they don't throw or hang.
        var options = new RedisSettings { Host = "127.0.0.1", Port = 1 }.ToConfigurationOptions();
        await using var down = await ConnectionMultiplexer.ConnectAsync(options);
        using var unavailable = new MetricCollector<long>(_meterFactory, TicketingMetrics.MeterName, "ticketing.ticket_lock.unavailable");

        var service = CreateService(down);

        var result = await service.TryAcquireAsync([Guid.NewGuid()], NewOwner(), Hold);
        await service.ReleaseAsync([Guid.NewGuid()], NewOwner());

        Assert.Equal(TicketLockResult.Unavailable, result);
        Assert.Equal(2, unavailable.GetMeasurementSnapshot().Sum(m => m.Value));
    }

    [Fact]
    public async Task TryAcquire_AnswersUnavailable_WhenRedisTimesOut()
    {
        using var unavailable = new MetricCollector<long>(_meterFactory, TicketingMetrics.MeterName, "ticketing.ticket_lock.unavailable");
        var service = CreateService(TimingOutRedis.Create());

        var result = await service.TryAcquireAsync([Guid.NewGuid()], NewOwner(), Hold);
        await service.ReleaseAsync([Guid.NewGuid()], NewOwner());

        Assert.Equal(TicketLockResult.Unavailable, result);
        Assert.Equal(2, unavailable.GetMeasurementSnapshot().Sum(m => m.Value));
    }

    // ---- Release ----

    [DockerFact]
    public async Task Release_RemovesTheOwnersLocks_SoTheTicketsCanBeLockedAgain()
    {
        var tickets = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var owner = NewOwner();
        var service = CreateService();
        await service.TryAcquireAsync(tickets, owner, Hold);

        await service.ReleaseAsync(tickets, owner);

        Assert.Equal(TicketLockResult.Acquired, await service.TryAcquireAsync(tickets, NewOwner(), Hold));
    }

    [DockerFact]
    public async Task Release_LeavesALockOfAnotherBooking_Alone()
    {
        var ticket = Guid.NewGuid();
        var service = CreateService();
        await service.TryAcquireAsync([ticket], NewOwner(), Hold);

        await service.ReleaseAsync([ticket], NewOwner());

        Assert.True(await Db.KeyExistsAsync(RedisTicketLockService.KeyFor(ticket)));
    }
}
