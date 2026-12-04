using System.Text.Json;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using ticketing_platform.Common.Telemetry;
using ticketing_platform.Services.SeatChanges;

namespace ticketing_platform.Services.HoldExpiry;

/// <summary>
/// Worker that consumes the <c>hold-expiry</c> queue, shared by every instance (competing consumers: each message is
/// handled once), and hands each booking to <see cref="IHoldExpiryHandler"/> in its own scope. A message is acked after
/// it's handled, so one in flight when the instance stops goes back to the queue. A handler that fails is tried once
/// more after <see cref="RetryDelay"/>; failing again, the message is dropped and the lazy expiration covers it.
/// </summary>
public sealed class HoldExpiryConsumer(
    IServiceScopeFactory scopeFactory,
    IOptions<RabbitMqSettings> settings,
    IOptions<BookingSettings> bookingSettings,
    TicketingMetrics metrics,
    ILogger<HoldExpiryConsumer> logger) : BackgroundService
{
    /// <summary>Messages the broker sends before waiting for their acks.</summary>
    public const ushort Prefetch = 16;

    /// <summary>Messages handled at once (each one reads the database and may call the payment provider).</summary>
    public const ushort Concurrency = 4;

    private static readonly TimeSpan RestartDelay = TimeSpan.FromSeconds(5);

    private readonly TaskCompletionSource _consuming = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>How long a failed message waits before it goes back to the queue (the database may be restarting).</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>The connection's name in the management UI.</summary>
    public string ConnectionName { get; } =
        $"ticketing-api hold-expiry consumer {Environment.MachineName.ToLowerInvariant()}.{Guid.NewGuid().ToString("N")[..8]}";

    /// <summary>Completes once the queue is consumed (the first time).</summary>
    public Task Consuming => _consuming.Task;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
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
                logger.LogWarning(e, "Hold expiry consumer failed; restarting in {Delay}", RestartDelay);
                await Task.Delay(RestartDelay, stoppingToken);
            }
        }
    }

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        var delay = HoldExpiryTopology.Delay(bookingSettings.Value, settings.Value);

        // The client recovers the connection, the declarations and the consumer by itself after a drop.
        await using var connection = await RabbitMqTopology.ConnectAsync(
            settings.Value, ConnectionName, logger, stoppingToken);
        await using var channel = await connection.CreateChannelAsync(
            new CreateChannelOptions(
                publisherConfirmationsEnabled: false, publisherConfirmationTrackingEnabled: false,
                consumerDispatchConcurrency: Concurrency),
            stoppingToken);

        // Declared here too, so the waiting queue's dead letters have somewhere to go even before the first publish.
        await HoldExpiryTopology.DeclareAsync(channel, delay, stoppingToken);
        await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: Prefetch, global: false, stoppingToken);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (_, delivery) => HandleAsync(channel, delivery);
        await channel.BasicConsumeAsync(HoldExpiryTopology.Queue, autoAck: false, consumer, stoppingToken);

        logger.LogInformation("Consuming hold expiries from queue {Queue}", HoldExpiryTopology.Queue);
        _consuming.TrySetResult();

        await Task.Delay(Timeout.Infinite, stoppingToken);
    }

    private async Task HandleAsync(IChannel channel, BasicDeliverEventArgs delivery)
    {
        var cancellationToken = delivery.CancellationToken;

        var message = Read(delivery);
        if (message is null)
        {
            // Acked: an unreadable message would fail the same on every redelivery.
            metrics.HoldExpiryDropped(HoldExpiryDropReasons.InvalidMessage);
            await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, cancellationToken);
            return;
        }

        try
        {
            await using (var scope = scopeFactory.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<IHoldExpiryHandler>()
                    .HandleAsync(message.BookingId, cancellationToken);
            }

            await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            if (delivery.Redelivered)
            {
                logger.LogWarning(e,
                    "Hold expiry of booking {BookingId} failed again; dropped, left to the lazy expiration",
                    message.BookingId);
                metrics.HoldExpiryDropped(HoldExpiryDropReasons.Failed);
                await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, cancellationToken);
                return;
            }

            logger.LogWarning(e, "Hold expiry of booking {BookingId} failed; retrying in {Delay}",
                message.BookingId, RetryDelay);
            await Task.Delay(RetryDelay, cancellationToken);
            await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: true, cancellationToken);
        }
    }

    private HoldExpiryMessage? Read(BasicDeliverEventArgs delivery)
    {
        try
        {
            var message = JsonSerializer.Deserialize<HoldExpiryMessage>(delivery.Body.Span, HoldExpiryTopology.JsonOptions);
            return message is { BookingId: var id } && id != Guid.Empty ? message : null;
        }
        catch (JsonException e)
        {
            logger.LogWarning(e, "Unreadable hold expiry message in queue {Queue}; dropped", HoldExpiryTopology.Queue);
            return null;
        }
    }
}
