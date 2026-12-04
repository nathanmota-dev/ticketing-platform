using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace ticketing_platform.Services.SeatChanges;

/// <summary>
/// The <c>RabbitMq</c> section: where the broker is (the docker-compose one by default), how the seat change queues
/// behave, and the margin of the hold expiry. Only read with <c>Features:RabbitMq</c> on.
/// </summary>
public sealed class RabbitMqSettings
{
    public const string SectionName = "RabbitMq";

    public string Host { get; init; } = "localhost";

    /// <summary>Without it, the protocol's default: 5672 (AMQP) or 5671 (AMQPS).</summary>
    public int Port { get; init; } = AmqpTcpEndpoint.UseDefaultPort;

    /// <summary>Without it, the docker-compose user (local development only).</summary>
    public string Username { get; init; } = "ticketing";

    public string Password { get; init; } = "ticketing";

    public string VirtualHost { get; init; } = "/";

    /// <summary>AMQPS, for a hosted broker such as CloudAMQP. The docker-compose broker is plain AMQP.</summary>
    public bool UseTls { get; init; }

    /// <summary>
    /// How long a seat change waits in an instance's queue before it's dropped. A change older than this is useless:
    /// the client reloads the seat map anyway.
    /// </summary>
    public TimeSpan SeatChangeTtl { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The most seat changes an instance's queue holds; past it, the oldest go first.</summary>
    public int SeatChangeQueueLimit { get; init; } = 10_000;

    /// <summary>
    /// How long after the hold a booking's expiry message comes out of the waiting queue. Covers the time between
    /// <c>ExpiresAt</c> (set when the reserve starts) and the publish, and the clock skew between instances, so the
    /// message never arrives while the booking isn't due yet.
    /// </summary>
    public TimeSpan HoldExpiryGrace { get; init; } = TimeSpan.FromSeconds(5);

    public bool IsValid() =>
        !string.IsNullOrWhiteSpace(Host) &&
        (Port == AmqpTcpEndpoint.UseDefaultPort || Port is > 0 and <= 65535) &&
        !string.IsNullOrWhiteSpace(Username) &&
        SeatChangeTtl > TimeSpan.Zero && SeatChangeQueueLimit > 0 &&
        HoldExpiryGrace >= TimeSpan.Zero;

    /// <summary>
    /// A connection factory that recovers the connection, and what was declared on it (exchange, queue, binding and
    /// consumer), by itself after the broker comes back.
    /// </summary>
    public ConnectionFactory CreateConnectionFactory(string clientName) => new()
    {
        HostName = Host,
        Port = Port == AmqpTcpEndpoint.UseDefaultPort ? (UseTls ? 5671 : 5672) : Port,
        UserName = Username,
        Password = Password,
        VirtualHost = VirtualHost,
        Ssl = new SslOption { Enabled = UseTls, ServerName = Host },
        ClientProvidedName = clientName,
        AutomaticRecoveryEnabled = true,
        TopologyRecoveryEnabled = true,
        NetworkRecoveryInterval = TimeSpan.FromSeconds(5),
        RequestedConnectionTimeout = TimeSpan.FromSeconds(5)
    };
}

public static class RabbitMqSettingsServiceCollectionExtensions
{
    /// <summary>
    /// Binds and validates the <c>RabbitMq</c> section, once: the seat changes and the hold expiry both call it.
    /// </summary>
    public static IServiceCollection AddRabbitMqSettings(this IServiceCollection services)
    {
        if (services.Any(d => d.ServiceType == typeof(IValidateOptions<RabbitMqSettings>)))
        {
            return services;
        }

        services.AddOptions<RabbitMqSettings>()
            .BindConfiguration(RabbitMqSettings.SectionName)
            .Validate(
                settings => settings.IsValid(),
                "RabbitMq needs a Host, a Port between 1 and 65535, a Username, a positive SeatChangeTtl and " +
                "SeatChangeQueueLimit, and a HoldExpiryGrace of zero or more.")
            .ValidateOnStart();

        return services;
    }
}
