using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using ticketing_platform.Common.Telemetry;
using ticketing_platform.Services.SeatChanges;

namespace ticketing_platform.Services.HoldExpiry;

/// <summary>
/// Worker that publishes the schedules queued by <see cref="RabbitMqHoldExpiryScheduler"/> to the waiting queue of the
/// current hold (<see cref="HoldExpiryTopology"/>), on its own connection. The messages are persistent and confirmed
/// by the broker, since each one stands for a booking that has to expire. Fails open: while the broker is down the
/// schedules are dropped and counted, and those bookings expire lazily. It connects in the background, so the API
/// starts without RabbitMQ.
/// </summary>
public sealed class HoldExpiryForwarder(
    RabbitMqHoldExpiryScheduler scheduler,
    IOptions<RabbitMqSettings> settings,
    IOptions<BookingSettings> bookingSettings,
    TicketingMetrics metrics,
    ILogger<HoldExpiryForwarder> logger) : BackgroundService
{
    /// <summary>Spans of the forwarder, so the publish continues the trace of the reserve.</summary>
    public const string ActivitySourceName = "TicketingPlatform.HoldExpiry";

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
                logger.LogWarning(e, "Hold expiry forwarder failed; restarting in {Delay}", RestartDelay);
                await Task.Delay(RestartDelay, stoppingToken);
            }
        }
    }

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        var delay = HoldExpiryTopology.Delay(bookingSettings.Value, settings.Value);
        var waitQueue = HoldExpiryTopology.WaitQueueName(delay);

        await using var connection = await RabbitMqTopology.ConnectAsync(
            settings.Value, $"ticketing-api hold-expiry publisher {Environment.MachineName}", logger, stoppingToken);
        // With confirmation tracking, every publish waits for the broker's ack (it's on disk) and throws on a nack or
        // when the message couldn't be routed (mandatory).
        await using var channel = await connection.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
            stoppingToken);
        await HoldExpiryTopology.DeclareAsync(channel, delay, stoppingToken);

        logger.LogInformation("Publishing hold expiries to queue {Queue}", waitQueue);

        var failing = false;
        await foreach (var (bookingId, trace) in scheduler.Pending.ReadAllAsync(stoppingToken))
        {
            // A child of the reserve's span; RabbitMQ.Client's publish span hangs from it and goes in the headers.
            using var activity = Source.StartActivity("hold-expiry forward", ActivityKind.Internal, trace);
            var properties = new BasicProperties
            {
                ContentType = "application/json",
                Type = HoldExpiryTopology.MessageType,
                MessageId = bookingId.ToString(),
                DeliveryMode = DeliveryModes.Persistent
            };
            var body = JsonSerializer.SerializeToUtf8Bytes(new HoldExpiryMessage(bookingId), HoldExpiryTopology.JsonOptions);
            try
            {
                await channel.BasicPublishAsync(
                    exchange: string.Empty, routingKey: waitQueue, mandatory: true, properties, body, stoppingToken);

                if (failing)
                {
                    failing = false;
                    logger.LogInformation("Publishing hold expiries to RabbitMQ again");
                }
            }
            catch (Exception e) when (e is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                // The connection is down and recovering, or the broker refused it: drop it and log once until it works.
                metrics.HoldExpiryDropped(HoldExpiryDropReasons.BrokerUnavailable);
                if (!failing)
                {
                    failing = true;
                    logger.LogWarning(e,
                        "Couldn't schedule the hold expiry of booking {BookingId}; dropping them until RabbitMQ is back",
                        bookingId);
                }
            }
        }
    }
}
