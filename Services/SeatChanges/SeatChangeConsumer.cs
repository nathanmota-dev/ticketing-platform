using System.Text.Json;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using ticketing_platform.Common.Telemetry;

namespace ticketing_platform.Services.SeatChanges;

/// <summary>
/// Worker that gives this instance its own queue on the <c>seat-changes</c> fanout exchange and hands every change to
/// the SSE clients of this instance (<see cref="SeatChangeHub"/>). The queue is exclusive and auto-delete, so it goes
/// away with the instance; its messages expire after <see cref="RabbitMqSettings.SeatChangeTtl"/>. When the connection
/// comes back after a drop, the clients are told to reload the seat map, since changes sent meanwhile never arrived.
/// </summary>
public sealed class SeatChangeConsumer(
    SeatChangeHub hub,
    IOptions<RabbitMqSettings> settings,
    TicketingMetrics metrics,
    ILogger<SeatChangeConsumer> logger) : BackgroundService
{
    /// <summary>Messages the broker sends before waiting for their acks.</summary>
    public const ushort Prefetch = 100;

    private static readonly TimeSpan RestartDelay = TimeSpan.FromSeconds(5);

    private readonly TaskCompletionSource _consuming = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>This instance's queue, named so it's easy to find in the management UI.</summary>
    public string QueueName { get; } =
        $"{RabbitMqTopology.SeatChangesExchange}.{Environment.MachineName.ToLowerInvariant()}.{Guid.NewGuid().ToString("N")[..8]}";

    /// <summary>The connection's name in the management UI, with the queue it reads.</summary>
    public string ConnectionName => $"ticketing-api consumer {QueueName}";

    /// <summary>Completes once the queue is bound and consumed (the first time).</summary>
    public Task Consuming => _consuming.Task;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var restarted = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunAsync(restarted, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                logger.LogWarning(e, "Seat change consumer failed; restarting in {Delay}", RestartDelay);
                restarted = true;
                await Task.Delay(RestartDelay, stoppingToken);
            }
        }
    }

    private async Task RunAsync(bool restarted, CancellationToken stoppingToken)
    {
        var options = settings.Value;

        await using var connection = await RabbitMqTopology.ConnectAsync(
            options, ConnectionName, logger, stoppingToken);

        // The client redeclares the queue, its binding and the consumer by itself; the clients only need to reload.
        connection.RecoverySucceededAsync += (_, _) =>
        {
            logger.LogInformation("RabbitMQ connection recovered; queue {Queue} consuming again", QueueName);
            hub.ResyncAll(SeatStreamResyncReasons.BrokerReconnected);
            return Task.CompletedTask;
        };

        await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);
        await RabbitMqTopology.DeclareSeatChangesExchangeAsync(channel, stoppingToken);

        await channel.QueueDeclareAsync(
            QueueName,
            durable: false,
            exclusive: true,
            autoDelete: true,
            arguments: new Dictionary<string, object?>
            {
                ["x-message-ttl"] = (long)options.SeatChangeTtl.TotalMilliseconds,
                ["x-max-length"] = (long)options.SeatChangeQueueLimit,
                ["x-overflow"] = "drop-head"
            },
            cancellationToken: stoppingToken);
        await channel.QueueBindAsync(
            QueueName, RabbitMqTopology.SeatChangesExchange, routingKey: string.Empty, cancellationToken: stoppingToken);
        await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: Prefetch, global: false, stoppingToken);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (_, delivery) => HandleAsync(channel, delivery);
        await channel.BasicConsumeAsync(QueueName, autoAck: false, consumer, stoppingToken);

        logger.LogInformation("Consuming seat changes from queue {Queue}", QueueName);
        if (restarted)
        {
            hub.ResyncAll(SeatStreamResyncReasons.BrokerReconnected);
        }

        _consuming.TrySetResult();

        await Task.Delay(Timeout.Infinite, stoppingToken);
    }

    private async Task HandleAsync(IChannel channel, BasicDeliverEventArgs delivery)
    {
        SeatChange? change = null;
        try
        {
            change = JsonSerializer.Deserialize<SeatChange>(delivery.Body.Span, SeatChange.JsonOptions);
        }
        catch (JsonException e)
        {
            logger.LogWarning(e, "Unreadable seat change in queue {Queue}; dropped", QueueName);
        }

        if (change?.Seats is null)
        {
            metrics.SeatChangeDropped(SeatChangeDropReasons.InvalidMessage);
        }
        else
        {
            hub.Dispatch(change);
        }

        // Acked either way: an unreadable message would fail the same on every redelivery.
        await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, delivery.CancellationToken);
    }
}
