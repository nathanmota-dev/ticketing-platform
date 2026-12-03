using ticketing_platform.Common;

namespace ticketing_platform.Services.Caching;

public static class EventCacheServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IEventService"/>. With <c>Features:Cache</c> off it's <see cref="EventService"/>, which reads
    /// the database; with it on, <see cref="CachedEventService"/> wraps it with the Redis cache. Call it after
    /// <c>AddTicketLock</c>, which registers the Redis connection this reuses.
    /// </summary>
    public static IServiceCollection AddEventService(this IServiceCollection services, IConfiguration configuration)
    {
        if (!FeatureSettings.From(configuration).Cache)
        {
            services.AddScoped<IEventService, EventService>();
            return services;
        }

        services.AddOptions<EventCacheSettings>()
            .BindConfiguration(EventCacheSettings.SectionName)
            .Validate(settings => settings.IsValid(), "EventCache:DetailsTtl and EventCache:ListTtl must be positive.")
            .ValidateOnStart();

        services.AddScoped<EventService>();
        services.AddScoped<IEventService>(sp =>
            ActivatorUtilities.CreateInstance<CachedEventService>(sp, sp.GetRequiredService<EventService>()));

        return services;
    }
}
