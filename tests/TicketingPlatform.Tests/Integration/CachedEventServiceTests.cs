using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using StackExchange.Redis;
using ticketing_platform.Common;
using ticketing_platform.Common.Telemetry;
using ticketing_platform.DTOs;
using ticketing_platform.Models;
using ticketing_platform.Services;
using ticketing_platform.Services.Caching;
using ticketing_platform.Services.Locking;
using ticketing_platform.Services.Security;
using TicketingPlatform.Tests.Common;

namespace TicketingPlatform.Tests.Integration;

/// <summary>
/// The event cache against a real Redis, with the database side (<see cref="EventService"/>) mocked: what is cached,
/// what clears it, and that every call still works when Redis is down.
/// </summary>
public class CachedEventServiceTests(RedisFixture redis) : IClassFixture<RedisFixture>, IDisposable
{
    private static readonly EventCacheSettings Settings = new();
    private static readonly CurrentUser Organizer = new(Guid.NewGuid(), IsAdmin: false);

    private readonly Mock<IEventService> _inner = new();
    private readonly TestMeterFactory _meterFactory = new();

    public void Dispose() => _meterFactory.Dispose();

    private CachedEventService CreateService(IConnectionMultiplexer? connection = null) =>
        new(
            _inner.Object,
            connection ?? redis.Connection,
            Options.Create(Settings),
            new TicketingMetrics(_meterFactory),
            NullLogger<CachedEventService>.Instance);

    private IDatabase Db => redis.Connection.GetDatabase();

    private async Task<long> ListVersionAsync() => (long?)await Db.StringGetAsync(CachedEventService.ListVersionKey) ?? 0;

    private static EventResponse NewEvent(EventStatus status = EventStatus.Published, Guid? id = null) => new()
    {
        Id = id ?? Guid.NewGuid(),
        Name = "Coldplay - Music of the Spheres",
        Description = "Turnê no Brasil.",
        Category = "show",
        StartsAt = new DateTime(2027, 3, 16, 0, 0, 0, DateTimeKind.Utc),
        EndsAt = null,
        Status = status,
        OrganizerId = Organizer.UserId,
        Venue = new EventVenueResponse
        {
            Id = Guid.NewGuid(),
            Name = "Allianz Parque",
            City = "São Paulo",
            State = "SP",
            Country = "BR"
        },
        FlyerKey = "events/flyers/0197a1b2-0000-7000-8000-000000000000/0197a1b2-0000-7000-8000-000000000001.png",
        FlyerUrl = "https://pub.example.r2.dev/events/flyers/0197a1b2-0000-7000-8000-000000000000/0197a1b2-0000-7000-8000-000000000001.png",
        CreatedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
        UpdatedAt = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc)
    };

    private static PagedResponse<EventSummaryResponse> PageOf(params EventResponse[] events) => new()
    {
        Items = events.Select(e => new EventSummaryResponse
        {
            Id = e.Id,
            Name = e.Name,
            Category = e.Category,
            StartsAt = e.StartsAt,
            EndsAt = e.EndsAt,
            Status = e.Status,
            OrganizerId = e.OrganizerId,
            Venue = e.Venue,
            FlyerUrl = e.FlyerUrl
        }).ToList(),
        Page = 1,
        PageSize = 20,
        Total = events.Length
    };

    private void InnerGetReturns(EventResponse ev) =>
        _inner.Setup(s => s.GetByIdAsync(ev.Id, It.IsAny<CurrentUser?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<EventResponse>.Success(ev));

    private static async Task<IConnectionMultiplexer> ConnectToDeadRedisAsync() =>
        // Nothing listens on port 1; the same options as the API, so this also checks they don't hang.
        await ConnectionMultiplexer.ConnectAsync(new RedisSettings { Host = "127.0.0.1", Port = 1 }.ToConfigurationOptions());

    // ---- GetById ----

    [DockerFact]
    public async Task GetById_ReturnsCachedEvent_OnSecondCall()
    {
        var ev = NewEvent();
        InnerGetReturns(ev);
        using var hits = new MetricCollector<long>(_meterFactory, TicketingMetrics.MeterName, "ticketing.event_cache.hits");
        var service = CreateService();

        await service.GetByIdAsync(ev.Id, caller: null);
        var second = await service.GetByIdAsync(ev.Id, caller: null);

        Assert.True(second.IsSuccess);
        Assert.Equal(ev.Id, second.Data!.Id);
        Assert.Equal(ev.Venue.City, second.Data.Venue.City);
        Assert.Equal(EventStatus.Published, second.Data.Status);
        Assert.Equal(ev.StartsAt, second.Data.StartsAt);
        _inner.Verify(s => s.GetByIdAsync(ev.Id, It.IsAny<CurrentUser?>(), It.IsAny<CancellationToken>()), Times.Once);
        var hit = Assert.Single(hits.GetMeasurementSnapshot());
        Assert.Equal("details", hit.Tags["kind"]);
    }

    [DockerFact]
    public async Task GetById_CachesWithTheDetailsTtl()
    {
        var ev = NewEvent(EventStatus.Cancelled);
        InnerGetReturns(ev);

        await CreateService().GetByIdAsync(ev.Id, caller: null);

        var ttl = await Db.KeyTimeToLiveAsync(CachedEventService.KeyFor(ev.Id));
        Assert.InRange(ttl!.Value, Settings.DetailsTtl - TimeSpan.FromSeconds(5), Settings.DetailsTtl);
    }

    [DockerFact]
    public async Task GetById_DoesNotCache_Draft()
    {
        var ev = NewEvent(EventStatus.Draft);
        InnerGetReturns(ev);

        await CreateService().GetByIdAsync(ev.Id, Organizer);

        Assert.False(await Db.KeyExistsAsync(CachedEventService.KeyFor(ev.Id)));
    }

    [DockerFact]
    public async Task GetById_DoesNotCache_NotFound()
    {
        var id = Guid.NewGuid();
        _inner.Setup(s => s.GetByIdAsync(id, It.IsAny<CurrentUser?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<EventResponse>.Failure(ErrorCode.EventNotFound));

        var result = await CreateService().GetByIdAsync(id, caller: null);

        Assert.Equal(ErrorCode.EventNotFound, result.Error);
        Assert.False(await Db.KeyExistsAsync(CachedEventService.KeyFor(id)));
    }

    [Fact]
    public async Task GetById_FallsBackToTheDatabase_WhenRedisIsDown()
    {
        var ev = NewEvent();
        InnerGetReturns(ev);
        await using var down = await ConnectToDeadRedisAsync();
        using var unavailable = new MetricCollector<long>(_meterFactory, TicketingMetrics.MeterName, "ticketing.event_cache.unavailable");

        var result = await CreateService(down).GetByIdAsync(ev.Id, caller: null);

        Assert.Equal(ev.Id, result.Data!.Id);
        // Only the read is tried: with Redis down, the value isn't written back.
        Assert.Equal(1, unavailable.GetMeasurementSnapshot().Sum(m => m.Value));
    }

    [Fact]
    public async Task GetById_FallsBackToTheDatabase_WhenRedisTimesOut()
    {
        var ev = NewEvent();
        InnerGetReturns(ev);
        using var unavailable = new MetricCollector<long>(_meterFactory, TicketingMetrics.MeterName, "ticketing.event_cache.unavailable");

        var result = await CreateService(TimingOutRedis.Create()).GetByIdAsync(ev.Id, caller: null);

        Assert.Equal(ev.Id, result.Data!.Id);
        Assert.Equal(1, unavailable.GetMeasurementSnapshot().Sum(m => m.Value));
    }

    // ---- List ----

    [DockerFact]
    public async Task List_ReturnsCachedPage_ForTheSameQuery()
    {
        var category = $"cat-{Guid.NewGuid()}";
        var page = PageOf(NewEvent(), NewEvent());
        _inner.Setup(s => s.ListAsync(It.IsAny<EventQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<PagedResponse<EventSummaryResponse>>.Success(page));
        var service = CreateService();

        await service.ListAsync(new EventQuery { Category = category });
        var second = await service.ListAsync(new EventQuery { Category = category });

        Assert.Equal(page.Items.Select(e => e.Id), second.Data!.Items.Select(e => e.Id));
        Assert.Equal(2, second.Data.Total);
        _inner.Verify(s => s.ListAsync(It.IsAny<EventQuery>(), It.IsAny<CancellationToken>()), Times.Once);
        var ttl = await Db.KeyTimeToLiveAsync(CachedEventService.ListKeyFor(new EventQuery { Category = category }, await ListVersionAsync()));
        Assert.InRange(ttl!.Value, Settings.ListTtl - TimeSpan.FromSeconds(5), Settings.ListTtl);
    }

    [Fact]
    public void ListKeyFor_IgnoresCaseAndSpaces_OfTextFilters()
    {
        var a = CachedEventService.ListKeyFor(new EventQuery { City = "São Paulo ", Search = " Rock" }, 3);
        var b = CachedEventService.ListKeyFor(new EventQuery { City = "são paulo", Search = "rock" }, 3);

        Assert.Equal(a, b);
    }

    [Theory]
    [InlineData(2, 20, 3)]
    [InlineData(1, 50, 3)]
    [InlineData(1, 20, 4)]
    public void ListKeyFor_Differs_ByPageSizeAndVersion(int page, int pageSize, long version)
    {
        var baseline = CachedEventService.ListKeyFor(new EventQuery(), 3);

        var other = CachedEventService.ListKeyFor(new EventQuery { Page = page, PageSize = pageSize }, version);

        Assert.NotEqual(baseline, other);
    }

    [Fact]
    public void ListKeyFor_Differs_ByFrom()
    {
        var withoutFrom = CachedEventService.ListKeyFor(new EventQuery(), 1);

        var withFrom = CachedEventService.ListKeyFor(new EventQuery { From = DateTimeOffset.UtcNow }, 1);

        Assert.NotEqual(withoutFrom, withFrom);
    }

    [Fact]
    public async Task List_FallsBackToTheDatabase_WhenRedisIsDown()
    {
        var page = PageOf(NewEvent());
        _inner.Setup(s => s.ListAsync(It.IsAny<EventQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<PagedResponse<EventSummaryResponse>>.Success(page));
        await using var down = await ConnectToDeadRedisAsync();

        var result = await CreateService(down).ListAsync(new EventQuery());

        Assert.Same(page, result.Data);
    }

    [Fact]
    public async Task List_FallsBackToTheDatabase_WhenRedisTimesOut()
    {
        var page = PageOf(NewEvent());
        _inner.Setup(s => s.ListAsync(It.IsAny<EventQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<PagedResponse<EventSummaryResponse>>.Success(page));

        var result = await CreateService(TimingOutRedis.Create()).ListAsync(new EventQuery());

        Assert.Same(page, result.Data);
    }

    // ---- Changes ----

    public static TheoryData<string> Changes => ["update", "publish", "cancel", "delete"];

    private Task<ServiceResult> ChangeAsync(CachedEventService service, string change, Guid id) => change switch
    {
        "update" => Cast(service.UpdateAsync(id, Organizer, new UpdateEventRequest())),
        "publish" => Cast(service.PublishAsync(id, Organizer)),
        "cancel" => Cast(service.CancelAsync(id, Organizer)),
        _ => service.DeleteAsync(id, Organizer)
    };

    private static async Task<ServiceResult> Cast<T>(Task<ServiceResult<T>> task) => await task;

    private void InnerChangeReturns(string change, Guid id, ErrorCode? error)
    {
        var withData = error is null
            ? ServiceResult<EventResponse>.Success(NewEvent(id: id))
            : ServiceResult<EventResponse>.Failure(error.Value);

        switch (change)
        {
            case "update":
                _inner.Setup(s => s.UpdateAsync(id, Organizer, It.IsAny<UpdateEventRequest>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(withData);
                break;
            case "publish":
                _inner.Setup(s => s.PublishAsync(id, Organizer, It.IsAny<CancellationToken>())).ReturnsAsync(withData);
                break;
            case "cancel":
                _inner.Setup(s => s.CancelAsync(id, Organizer, It.IsAny<CancellationToken>())).ReturnsAsync(withData);
                break;
            default:
                _inner.Setup(s => s.DeleteAsync(id, Organizer, It.IsAny<CancellationToken>()))
                    .ReturnsAsync(error is null ? ServiceResult.Success() : ServiceResult.Failure(error.Value));
                break;
        }
    }

    [DockerTheory]
    [MemberData(nameof(Changes))]
    public async Task Change_ClearsDetailsAndMovesTheList_OnSuccess(string change)
    {
        var ev = NewEvent();
        InnerGetReturns(ev);
        InnerChangeReturns(change, ev.Id, error: null);
        var service = CreateService();
        await service.GetByIdAsync(ev.Id, caller: null);
        var version = await ListVersionAsync();

        var result = await ChangeAsync(service, change, ev.Id);

        Assert.True(result.IsSuccess);
        Assert.False(await Db.KeyExistsAsync(CachedEventService.KeyFor(ev.Id)));
        Assert.Equal(version + 1, await ListVersionAsync());
    }

    [DockerTheory]
    [MemberData(nameof(Changes))]
    public async Task Change_KeepsTheCache_OnFailure(string change)
    {
        var ev = NewEvent();
        InnerGetReturns(ev);
        InnerChangeReturns(change, ev.Id, ErrorCode.Forbidden);
        var service = CreateService();
        await service.GetByIdAsync(ev.Id, caller: null);
        var version = await ListVersionAsync();

        var result = await ChangeAsync(service, change, ev.Id);

        Assert.Equal(ErrorCode.Forbidden, result.Error);
        Assert.True(await Db.KeyExistsAsync(CachedEventService.KeyFor(ev.Id)));
        Assert.Equal(version, await ListVersionAsync());
    }

    [Fact]
    public async Task Change_StillSucceeds_WhenRedisIsDown()
    {
        var id = Guid.NewGuid();
        InnerChangeReturns("cancel", id, error: null);
        await using var down = await ConnectToDeadRedisAsync();
        using var unavailable = new MetricCollector<long>(_meterFactory, TicketingMetrics.MeterName, "ticketing.event_cache.unavailable");

        var result = await CreateService(down).CancelAsync(id, Organizer);

        Assert.True(result.IsSuccess);
        var call = Assert.Single(unavailable.GetMeasurementSnapshot());
        Assert.Equal("invalidate", call.Tags["kind"]);
    }

    [Fact]
    public async Task Change_StillSucceeds_WhenRedisTimesOut()
    {
        var id = Guid.NewGuid();
        InnerChangeReturns("cancel", id, error: null);

        var result = await CreateService(TimingOutRedis.Create()).CancelAsync(id, Organizer);

        Assert.True(result.IsSuccess);
    }

    // ---- Pass-through ----

    [Fact]
    public async Task ListMineAndCreate_GoStraightToTheDatabase()
    {
        var query = new MyEventsQuery();
        var request = new CreateEventRequest();
        var redisMock = new Mock<IConnectionMultiplexer>(MockBehavior.Strict);
        var service = new CachedEventService(
            _inner.Object, redisMock.Object, Options.Create(Settings), new TicketingMetrics(_meterFactory),
            NullLogger<CachedEventService>.Instance);

        await service.ListMineAsync(Organizer, query);
        await service.CreateAsync(Organizer, request);

        _inner.Verify(s => s.ListMineAsync(Organizer, query, It.IsAny<CancellationToken>()), Times.Once);
        _inner.Verify(s => s.CreateAsync(Organizer, request, It.IsAny<CancellationToken>()), Times.Once);
    }
}
