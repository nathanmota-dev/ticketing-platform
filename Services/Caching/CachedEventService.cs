using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using ticketing_platform.Common;
using ticketing_platform.Common.Telemetry;
using ticketing_platform.DTOs;
using ticketing_platform.Models;
using ticketing_platform.Services.Security;

namespace ticketing_platform.Services.Caching;

/// <summary>
/// Caches the public event reads in Redis, in front of <see cref="EventService"/> (used when <c>Features:Cache</c> is on).
/// Only data that is the same for everyone is cached: a published or cancelled event's details, and pages of the
/// public list. Every change to an event deletes its details and moves the list to a new version, so the old pages are
/// never read again and expire on their own. Plain commands only (GET, SET with TTL, DEL, INCR), no scripts.
/// Redis only speeds up reads: when it's down or times out, every call goes to the database (fail open).
/// </summary>
public sealed class CachedEventService(
    IEventService inner,
    IConnectionMultiplexer redis,
    IOptions<EventCacheSettings> settings,
    TicketingMetrics metrics,
    ILogger<CachedEventService> logger) : IEventService
{
    public const string DetailsKeyPrefix = "event:";
    public const string ListKeyPrefix = "events:list:v";

    /// <summary>Bumped by every change to an event; it's part of every list key.</summary>
    public static readonly RedisKey ListVersionKey = "events:list:version";

    private const string Details = "details";
    private const string List = "list";
    private const string Invalidate = "invalidate";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static RedisKey KeyFor(Guid eventId) => DetailsKeyPrefix + eventId;

    /// <summary>
    /// The list key of <paramref name="query"/> in <paramref name="version"/>. Text filters are compared ignoring case
    /// and surrounding spaces, like the database does, so they share the key. The filters are hashed, which keeps the
    /// key short whatever the search term.
    /// </summary>
    public static RedisKey ListKeyFor(EventQuery query, long version)
    {
        var filters = string.Join(
            '\n',
            Normalize(query.Search),
            Normalize(query.City),
            Normalize(query.Category),
            // No "from" means "from now": the page keeps the moment it was read, for at most ListTtl.
            query.From?.UtcTicks.ToString(CultureInfo.InvariantCulture) ?? "now",
            query.To?.UtcTicks.ToString(CultureInfo.InvariantCulture) ?? "-",
            query.Page.ToString(CultureInfo.InvariantCulture),
            query.PageSize.ToString(CultureInfo.InvariantCulture));

        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(filters)));
        return $"{ListKeyPrefix}{version}:{hash}";
    }

    public async Task<ServiceResult<EventResponse>> GetByIdAsync(
        Guid id, CurrentUser? caller, CancellationToken cancellationToken = default)
    {
        var key = KeyFor(id);
        var (cached, reachable) = await TryGetAsync<EventResponse>(key, Details);
        if (cached is not null)
        {
            return ServiceResult<EventResponse>.Success(cached);
        }

        var result = await inner.GetByIdAsync(id, caller, cancellationToken);

        // A draft is only seen by its organizer and admins, so it never goes to the shared cache. Missing ids aren't
        // cached either, or anyone could fill Redis with random ones.
        if (reachable && result is { IsSuccess: true, Data.Status: not EventStatus.Draft })
        {
            await TrySetAsync(key, result.Data, settings.Value.DetailsTtl, Details);
        }

        return result;
    }

    public async Task<ServiceResult<PagedResponse<EventSummaryResponse>>> ListAsync(
        EventQuery query, CancellationToken cancellationToken = default)
    {
        RedisKey? key = null;
        try
        {
            var db = redis.GetDatabase();
            var version = (long?)await db.StringGetAsync(ListVersionKey) ?? 0;
            key = ListKeyFor(query, version);

            var cached = Deserialize<PagedResponse<EventSummaryResponse>>(await db.StringGetAsync(key.Value));
            if (cached is not null)
            {
                metrics.EventCacheHit(List);
                return ServiceResult<PagedResponse<EventSummaryResponse>>.Success(cached);
            }

            metrics.EventCacheMiss(List);
        }
        catch (Exception ex) when (ex is RedisException or RedisTimeoutException)
        {
            Unavailable(ex, List);
        }

        var result = await inner.ListAsync(query, cancellationToken);

        if (key is not null && result is { IsSuccess: true, Data: not null })
        {
            await TrySetAsync(key.Value, result.Data, settings.Value.ListTtl, List);
        }

        return result;
    }

    // The organizer's own list has drafts and is private: always from the database.
    public Task<ServiceResult<PagedResponse<EventSummaryResponse>>> ListMineAsync(
        CurrentUser caller, MyEventsQuery query, CancellationToken cancellationToken = default) =>
        inner.ListMineAsync(caller, query, cancellationToken);

    // A new event is a draft, which isn't in any public read yet.
    public Task<ServiceResult<EventResponse>> CreateAsync(
        CurrentUser caller, CreateEventRequest request, CancellationToken cancellationToken = default) =>
        inner.CreateAsync(caller, request, cancellationToken);

    public async Task<ServiceResult<EventResponse>> UpdateAsync(
        Guid id, CurrentUser caller, UpdateEventRequest request, CancellationToken cancellationToken = default) =>
        await InvalidatingAsync(id, inner.UpdateAsync(id, caller, request, cancellationToken));

    public async Task<ServiceResult> DeleteAsync(Guid id, CurrentUser caller, CancellationToken cancellationToken = default) =>
        await InvalidatingAsync(id, inner.DeleteAsync(id, caller, cancellationToken));

    public async Task<ServiceResult<EventResponse>> PublishAsync(
        Guid id, CurrentUser caller, CancellationToken cancellationToken = default) =>
        await InvalidatingAsync(id, inner.PublishAsync(id, caller, cancellationToken));

    public async Task<ServiceResult<EventResponse>> CancelAsync(
        Guid id, CurrentUser caller, CancellationToken cancellationToken = default) =>
        await InvalidatingAsync(id, inner.CancelAsync(id, caller, cancellationToken));

    /// <summary>
    /// Runs a change and, when it succeeds (it's already committed), deletes the event's details and moves the list to
    /// a new version. When Redis can't be reached, the change still succeeds and the cache catches up by TTL.
    /// </summary>
    private async Task<TResult> InvalidatingAsync<TResult>(Guid id, Task<TResult> change) where TResult : ServiceResult
    {
        var result = await change;
        if (!result.IsSuccess)
        {
            return result;
        }

        try
        {
            var db = redis.GetDatabase();
            await Task.WhenAll(db.KeyDeleteAsync(KeyFor(id)), db.StringIncrementAsync(ListVersionKey));
        }
        catch (Exception ex) when (ex is RedisException or RedisTimeoutException)
        {
            Unavailable(ex, Invalidate);
        }

        return result;
    }

    /// <summary>
    /// Reads a cached value. <c>Reachable</c> is false when Redis is down, so the caller doesn't try to write it back.
    /// </summary>
    private async Task<(T? Value, bool Reachable)> TryGetAsync<T>(RedisKey key, string kind) where T : class
    {
        try
        {
            var value = Deserialize<T>(await redis.GetDatabase().StringGetAsync(key));
            if (value is null)
            {
                metrics.EventCacheMiss(kind);
            }
            else
            {
                metrics.EventCacheHit(kind);
            }

            return (value, true);
        }
        catch (Exception ex) when (ex is RedisException or RedisTimeoutException)
        {
            Unavailable(ex, kind);
            return (null, false);
        }
    }

    private async Task TrySetAsync<T>(RedisKey key, T value, TimeSpan ttl, string kind)
    {
        try
        {
            await redis.GetDatabase().StringSetAsync(key, JsonSerializer.Serialize(value, JsonOptions), ttl);
        }
        catch (Exception ex) when (ex is RedisException or RedisTimeoutException)
        {
            Unavailable(ex, kind);
        }
    }

    private static T? Deserialize<T>(RedisValue value) where T : class =>
        value.IsNullOrEmpty ? null : JsonSerializer.Deserialize<T>(value.ToString(), JsonOptions);

    private void Unavailable(Exception ex, string kind)
    {
        metrics.EventCacheUnavailable(kind);
        logger.LogWarning(ex, "Event cache unavailable ({Kind}); falling back to the database", kind);
    }

    private static string Normalize(string? text) =>
        string.IsNullOrWhiteSpace(text) ? string.Empty : text.Trim().ToLowerInvariant();
}
