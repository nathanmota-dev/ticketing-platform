using StackExchange.Redis;
using ticketing_platform.Services.Locking;

namespace ticketing_platform.Services;

public static class RedisServiceCollectionExtensions
{
    /// <summary>
    /// The Redis connection (the <c>Redis</c> section, or the docker-compose Redis without it), shared by the ticket
    /// lock and the rate limiter. The connection doesn't abort when Redis is down, so the API starts anyway and both
    /// fail open.
    /// </summary>
    public static IServiceCollection AddRedis(this IServiceCollection services, IConfiguration configuration)
    {
        var settings = configuration.GetSection(RedisSettings.SectionName).Get<RedisSettings>() ?? new RedisSettings();

        services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(settings.ToConfigurationOptions()));

        return services;
    }
}
