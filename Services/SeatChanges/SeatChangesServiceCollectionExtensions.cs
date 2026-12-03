using ticketing_platform.Common;

namespace ticketing_platform.Services.SeatChanges;

public static class SeatChangesServiceCollectionExtensions
{
    /// <summary>
    /// Registers the seat changes streamed by SSE. The <see cref="SeatChangeHub"/> (this instance's clients) always.
    /// With <c>Features:RabbitMq</c> off, <see cref="InMemorySeatChangePublisher"/> hands every change to the hub (one
    /// instance). With it on, <see cref="RabbitMqSeatChangePublisher"/> and two workers: <see cref="SeatChangeForwarder"/>
    /// publishes to the fanout exchange and <see cref="SeatChangeConsumer"/> reads this instance's queue into the hub.
    /// </summary>
    public static IServiceCollection AddSeatChanges(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<SeatChangeHub>();

        if (!FeatureSettings.From(configuration).RabbitMq)
        {
            services.AddSingleton<ISeatChangePublisher, InMemorySeatChangePublisher>();
            return services;
        }

        services.AddOptions<RabbitMqSettings>()
            .BindConfiguration(RabbitMqSettings.SectionName)
            .Validate(
                settings => settings.IsValid(),
                "RabbitMq needs a Host, a Port between 1 and 65535, a Username, and a positive SeatChangeTtl and SeatChangeQueueLimit.")
            .ValidateOnStart();

        services.AddSingleton<RabbitMqSeatChangePublisher>();
        services.AddSingleton<ISeatChangePublisher>(sp => sp.GetRequiredService<RabbitMqSeatChangePublisher>());
        services.AddHostedService<SeatChangeForwarder>();
        services.AddSingleton<SeatChangeConsumer>();
        services.AddHostedService(sp => sp.GetRequiredService<SeatChangeConsumer>());

        return services;
    }
}
