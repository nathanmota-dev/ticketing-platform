using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using StackExchange.Redis;
using ticketing_platform.Common.Telemetry;
using ticketing_platform.Services.Locking;
using ticketing_platform.Services.RateLimiting;
using TicketingPlatform.Tests.Common;

namespace TicketingPlatform.Tests.Integration;

/// <summary>The fixed window counters against a real Redis: the limit, one counter per user, the next window, TTL.</summary>
public class RedisUserRateLimiterTests(RedisFixture redis) : IClassFixture<RedisFixture>
{
    private const int Limit = 3;
    private const int WindowSeconds = 60;

    // Ten seconds into a window, so the expected Retry-After is 50 s.
    private DateTimeOffset _now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000 / WindowSeconds * WindowSeconds + 10);

    private readonly TestMeterFactory _meterFactory = new();

    private RedisUserRateLimiter CreateLimiter(IConnectionMultiplexer? connection = null)
    {
        var time = new Mock<TimeProvider>();
        time.Setup(t => t.GetUtcNow()).Returns(() => _now);
        var settings = Options.Create(new RateLimitSettings
        {
            Reserve = new RateLimitPolicySettings { PermitLimit = Limit, WindowSeconds = WindowSeconds }
        });

        return new RedisUserRateLimiter(
            connection ?? redis.Connection, settings, time.Object, new TicketingMetrics(_meterFactory),
            NullLogger<RedisUserRateLimiter>.Instance);
    }

    private async Task<RateLimitResult[]> AcquireAsync(RedisUserRateLimiter limiter, Guid userId, int times)
    {
        var results = new RateLimitResult[times];
        for (var i = 0; i < times; i++)
        {
            results[i] = await limiter.TryAcquireAsync(RateLimitPolicies.Reserve, userId);
        }

        return results;
    }

    [DockerFact]
    public async Task TryAcquire_LimitsTheRequestOverTheLimit_UntilTheWindowEnds()
    {
        using var rejected = new MetricCollector<long>(_meterFactory, TicketingMetrics.MeterName, "ticketing.rate_limit.rejected");
        var limiter = CreateLimiter();

        var results = await AcquireAsync(limiter, Guid.NewGuid(), Limit + 1);

        Assert.All(results[..Limit], r => Assert.Equal(RateLimitOutcome.Allowed, r.Outcome));
        Assert.Equal(RateLimitOutcome.Limited, results[Limit].Outcome);
        Assert.Equal(TimeSpan.FromSeconds(50), results[Limit].RetryAfter);
        var measurement = Assert.Single(rejected.GetMeasurementSnapshot());
        Assert.Equal(RateLimitPolicies.Reserve, measurement.Tags["policy"]);
    }

    [DockerFact]
    public async Task TryAcquire_CountsEachUserSeparately()
    {
        var limiter = CreateLimiter();
        await AcquireAsync(limiter, Guid.NewGuid(), Limit + 1);

        var other = await limiter.TryAcquireAsync(RateLimitPolicies.Reserve, Guid.NewGuid());

        Assert.Equal(RateLimitOutcome.Allowed, other.Outcome);
    }

    [DockerFact]
    public async Task TryAcquire_AllowsAgain_InTheNextWindow()
    {
        var limiter = CreateLimiter();
        var userId = Guid.NewGuid();
        await AcquireAsync(limiter, userId, Limit + 1);

        _now = _now.AddSeconds(WindowSeconds);
        var next = await limiter.TryAcquireAsync(RateLimitPolicies.Reserve, userId);

        Assert.Equal(RateLimitOutcome.Allowed, next.Outcome);
    }

    [DockerFact]
    public async Task TryAcquire_SetsTheKeyTtlToTheWindow()
    {
        var limiter = CreateLimiter();
        var userId = Guid.NewGuid();

        await limiter.TryAcquireAsync(RateLimitPolicies.Reserve, userId);

        var key = RedisUserRateLimiter.KeyFor(RateLimitPolicies.Reserve, userId, _now.ToUnixTimeSeconds() / WindowSeconds);
        var ttl = await redis.Connection.GetDatabase().KeyTimeToLiveAsync(key);
        Assert.NotNull(ttl);
        Assert.InRange(ttl.Value, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(WindowSeconds));
    }

    [Fact]
    public async Task TryAcquire_AnswersUnavailable_WhenRedisIsDown()
    {
        // Nothing listens on port 1; the same options as the API, so this also checks they don't throw or hang.
        var options = new RedisSettings { Host = "127.0.0.1", Port = 1 }.ToConfigurationOptions();
        await using var down = await ConnectionMultiplexer.ConnectAsync(options);
        using var unavailable = new MetricCollector<long>(_meterFactory, TicketingMetrics.MeterName, "ticketing.rate_limit.unavailable");

        var result = await CreateLimiter(down).TryAcquireAsync(RateLimitPolicies.Reserve, Guid.NewGuid());

        Assert.Equal(RateLimitOutcome.Unavailable, result.Outcome);
        Assert.Equal(1, unavailable.GetMeasurementSnapshot().Sum(m => m.Value));
    }
}
