using RabbitMQ.Client;

namespace ticketing_platform.Services.SeatChanges;

/// <summary>Names and declarations shared by the forwarder and the consumer, plus connecting with retries.</summary>
public static class RabbitMqTopology
{
    /// <summary>The fanout exchange: every queue bound to it gets a copy of every change.</summary>
    public const string SeatChangesExchange = "seat-changes";

    /// <summary>The <c>type</c> property of the messages, to tell them apart in the management UI.</summary>
    public const string SeatChangeMessageType = "seat-change";

    private static readonly TimeSpan FirstRetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);

    /// <summary>Durable, so it's there for an instance that starts while the others run.</summary>
    public static Task DeclareSeatChangesExchangeAsync(IChannel channel, CancellationToken cancellationToken) =>
        channel.ExchangeDeclareAsync(
            SeatChangesExchange, ExchangeType.Fanout, durable: true, autoDelete: false, cancellationToken: cancellationToken);

    /// <summary>
    /// Opens a connection, trying again with a growing delay (up to 30 s) while the broker can't be reached. Once open,
    /// the client recovers it by itself. Returns only when connected, or throws when <paramref name="cancellationToken"/>
    /// is cancelled.
    /// </summary>
    public static async Task<IConnection> ConnectAsync(
        RabbitMqSettings settings, string clientName, ILogger logger, CancellationToken cancellationToken)
    {
        var factory = settings.CreateConnectionFactory(clientName);
        var delay = FirstRetryDelay;

        while (true)
        {
            try
            {
                var connection = await factory.CreateConnectionAsync(cancellationToken);
                logger.LogInformation("Connected to RabbitMQ at {Host}:{Port} as {ClientName}",
                    settings.Host, factory.Port, clientName);
                return connection;
            }
            catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(e, "RabbitMQ at {Host}:{Port} unreachable for {ClientName}; retrying in {Delay}",
                    settings.Host, factory.Port, clientName, delay);
            }

            await Task.Delay(delay, cancellationToken);
            delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaxRetryDelay.Ticks));
        }
    }
}
