using ticketing_platform.Common;
using ticketing_platform.Services.SeatChanges;

namespace ticketing_platform.Services.HoldExpiry;

public static class HoldExpiryServiceCollectionExtensions
{
    /// <summary>
    /// Registers the proactive expiry of holds. With <c>Features:RabbitMq</c> off, <see cref="NoOpHoldExpiryScheduler"/>:
    /// the holds only expire lazily. With it on, <see cref="RabbitMqHoldExpiryScheduler"/> and two workers:
    /// <see cref="HoldExpiryForwarder"/> publishes to the waiting queue, and <see cref="HoldExpiryConsumer"/> reads the
    /// dead letters into <see cref="HoldExpiryHandler"/>.
    /// </summary>
    public static IServiceCollection AddHoldExpiry(this IServiceCollection services, IConfiguration configuration)
    {
        if (!FeatureSettings.From(configuration).RabbitMq)
        {
            services.AddSingleton<IHoldExpiryScheduler, NoOpHoldExpiryScheduler>();
            return services;
        }

        services.AddRabbitMqSettings();

        services.AddSingleton<RabbitMqHoldExpiryScheduler>();
        services.AddSingleton<IHoldExpiryScheduler>(sp => sp.GetRequiredService<RabbitMqHoldExpiryScheduler>());
        services.AddHostedService<HoldExpiryForwarder>();
        services.AddScoped<IHoldExpiryHandler, HoldExpiryHandler>();
        services.AddSingleton<HoldExpiryConsumer>();
        services.AddHostedService(sp => sp.GetRequiredService<HoldExpiryConsumer>());

        return services;
    }
}
