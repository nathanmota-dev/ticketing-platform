namespace ticketing_platform.Services.Caching;

/// <summary>
/// The <c>EventCache</c> section of the configuration, used when <c>Features:Cache</c> is on. Every field is optional.
/// </summary>
public sealed class EventCacheSettings
{
    public const string SectionName = "EventCache";

    /// <summary>
    /// How long an event's details stay cached. Changes to the event clear it at once; this only bounds what isn't
    /// cleared, such as an edit to the event's venue.
    /// </summary>
    public TimeSpan DetailsTtl { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How long a page of the public list stays cached. Short, because a list without <c>from</c> starts at the moment
    /// it was read: an event that has started leaves the cached page only when the page expires.
    /// </summary>
    public TimeSpan ListTtl { get; init; } = TimeSpan.FromSeconds(30);

    public bool IsValid() => DetailsTtl > TimeSpan.Zero && ListTtl > TimeSpan.Zero;
}
