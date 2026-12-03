namespace ticketing_platform.Services.Locking;

public static class TicketLockServiceCollectionExtensions
{
    /// <summary>The ticket lock. Needs the Redis connection from <see cref="RedisServiceCollectionExtensions.AddRedis"/>.</summary>
    public static IServiceCollection AddTicketLock(this IServiceCollection services)
    {
        services.AddSingleton<ITicketLockService, RedisTicketLockService>();

        return services;
    }
}
