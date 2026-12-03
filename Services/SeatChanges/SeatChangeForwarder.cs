using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using ticketing_platform.Common.Telemetry;

namespace ticketing_platform.Services.SeatChanges;

/// <summary>
/// Worker that publishes the changes queued by <see cref="RabbitMqSeatChangePublisher"/> to the <c>seat-changes</c>
/// fanout exchange, on its own connection (RabbitMQ advises separate connections for publishing and consuming). Fails
/// open: while the broker is down the changes are dropped and counted, and the API keeps working. It connects in the
/// background, so the API starts without RabbitMQ.
/// </summary>
public sealed class SeatChangeForwarder(
    RabbitMqSeatChangePublisher publisher,
    IOptions<RabbitMqSettings> settings,
    TicketingMetrics metrics,
    ILogger<SeatChangeForwarder> logger) : BackgroundService
{
    /// <summary>Spans of the forwarder, so the publish continues the trace of the request that made the change.</summary>
    public const string ActivitySourceName = "TicketingPlatform.SeatChanges";

    private static readonly ActivitySource Source = new(ActivitySourceName);
    private static readonly TimeSpan RestartDelay = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // The client recovers a connection that drops; this loop covers what it doesn't (the first connection, or a
        // declaration that failed), so an exception never stops the API.
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                logger.LogWarning(e, "Seat change forwarder failed; restarting in {Delay}", RestartDelay);
                await Task.Delay(RestartDelay, stoppingToken);
            }
        }
    }

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        await using var connection = await RabbitMqTopology.ConnectAsync(
            settings.Value, $"ticketing-api publisher {Environment.MachineName}", logger, stoppingToken);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);
        await RabbitMqTopology.DeclareSeatChangesExchangeAsync(channel, stoppingToken);

        var properties = new BasicProperties
        {
            ContentType = "application/json",
            Type = RabbitMqTopology.SeatChangeMessageType,
            // Not written to disk: a change is only worth something for a few seconds.
            DeliveryMode = DeliveryModes.Transient
        };

        var failing = false;
        await foreach (var (change, trace) in publisher.Pending.ReadAllAsync(stoppingToken))
        {
            // A child of the request's span; RabbitMQ.Client's publish span hangs from it and goes in the headers.
            using var activity = Source.StartActivity("seat-changes forward", ActivityKind.Internal, trace);
            var body = JsonSerializer.SerializeToUtf8Bytes(change, SeatChange.JsonOptions);
            try
            {
                await channel.BasicPublishAsync(
                    RabbitMqTopology.SeatChangesExchange, routingKey: string.Empty, mandatory: false, properties, body,
                    stoppingToken);

                if (failing)
                {
                    failing = false;
                    logger.LogInformation("Publishing seat changes to RabbitMQ again");
                }
            }
            catch (Exception e) when (e is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                // The connection is down and recovering: drop the change and log once until it comes back.
                metrics.SeatChangeDropped(SeatChangeDropReasons.BrokerUnavailable);
                if (!failing)
                {
                    failing = true;
                    logger.LogWarning(e, "Couldn't publish a seat change of event {EventId}; dropping them until RabbitMQ is back",
                        change.EventId);
                }
            }
        }
    }
}
