using Microsoft.Extensions.Options;
using ticketing_platform.Common;

namespace ticketing_platform.Services.WaitingQueue;

public static class WaitingQueueServiceCollectionExtensions
{
    /// <summary>
    /// Registers the waiting queue. With <c>Features:WaitingQueue</c> off it's <see cref="DisabledWaitingQueue"/>, which
    /// admits everyone; with it on, <see cref="RedisWaitingQueue"/>, with the <c>WaitingQueue</c> settings checked at
    /// startup. Call it after <c>AddRedis</c>, which registers the Redis connection this reuses, and after the
    /// <c>Bookings</c> settings, which the pass has to outlast.
    /// </summary>
    public static IServiceCollection AddWaitingQueue(this IServiceCollection services, IConfiguration configuration)
    {
        var options = services.AddOptions<WaitingQueueSettings>().BindConfiguration(WaitingQueueSettings.SectionName);
        services.AddScoped<IWaitingQueueService, WaitingQueueService>();

        if (!FeatureSettings.From(configuration).WaitingQueue)
        {
            services.AddSingleton<IWaitingQueue, DisabledWaitingQueue>();
            return services;
        }

        options
            .Validate(
                settings => settings.IsValid(),
                "WaitingQueue:MaxActiveBuyers, PassMinutes and PollSeconds must be positive, and IdleSeconds at least twice PollSeconds.")
            .Validate<IOptions<BookingSettings>>(
                (settings, bookings) => settings.PassMinutes >= bookings.Value.HoldMinutes,
                "WaitingQueue:PassMinutes must be at least Bookings:HoldMinutes, so a reserve made with the pass can be paid.")
            .ValidateOnStart();

        services.AddSingleton<IWaitingQueue, RedisWaitingQueue>();

        return services;
    }
}
