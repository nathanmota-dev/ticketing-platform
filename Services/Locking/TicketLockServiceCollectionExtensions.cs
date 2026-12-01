using StackExchange.Redis;

namespace ticketing_platform.Services.Locking;

public static class TicketLockServiceCollectionExtensions
{
    /// <summary>
    /// The Redis connection (the <c>Redis</c> section, or the docker-compose Redis without it) and the ticket lock.
    /// The connection doesn't abort when Redis is down, so the API starts anyway and the lock fails open.
    /// </summary>
    public static IServiceCollection AddTicketLock(this IServiceCollection services, IConfiguration configuration)
    {
        var settings = configuration.GetSection(RedisSettings.SectionName).Get<RedisSettings>() ?? new RedisSettings();

        services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(settings.ToConfigurationOptions()));
        services.AddSingleton<ITicketLockService, RedisTicketLockService>();

        return services;
    }
}
