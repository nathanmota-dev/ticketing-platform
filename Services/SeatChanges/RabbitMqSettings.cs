using RabbitMQ.Client;

namespace ticketing_platform.Services.SeatChanges;

/// <summary>
/// The <c>RabbitMq</c> section: where the broker is (the docker-compose one by default) and how the seat change queues
/// behave. Only read with <c>Features:RabbitMq</c> on.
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

    public bool IsValid() =>
        !string.IsNullOrWhiteSpace(Host) &&
        (Port == AmqpTcpEndpoint.UseDefaultPort || Port is > 0 and <= 65535) &&
        !string.IsNullOrWhiteSpace(Username) &&
        SeatChangeTtl > TimeSpan.Zero && SeatChangeQueueLimit > 0;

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
