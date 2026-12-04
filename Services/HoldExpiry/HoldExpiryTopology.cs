using System.Text.Json;
using RabbitMQ.Client;
using ticketing_platform.Services.SeatChanges;

namespace ticketing_platform.Services.HoldExpiry;

/// <summary>
/// The RabbitMQ topology of the hold expiry, declared by both the forwarder and the consumer (declaring is idempotent):
/// <list type="bullet">
/// <item>a waiting queue per delay, <c>hold-expiry.wait.&lt;N&gt;s</c>, durable and without consumers, whose
/// <c>x-message-ttl</c> is the hold plus <see cref="RabbitMqSettings.HoldExpiryGrace"/>. Every message waits the same,
/// so the queue's order is the order they expire in (RabbitMQ only expires the message at the head of a queue);</item>
/// <item>its dead-letter exchange, <c>hold-expiry</c> (fanout), where the expired messages go;</item>
/// <item>the <c>hold-expiry</c> queue, durable and shared by every instance: each message is handled once.</item>
/// </list>
/// The delay is in the waiting queue's name because RabbitMQ refuses to declare a queue again with another TTL: when
/// <c>Bookings:HoldMinutes</c> changes, a new queue is used and the old one empties into the same exchange.
/// </summary>
public static class HoldExpiryTopology
{
    /// <summary>The dead-letter exchange of the waiting queues.</summary>
    public const string Exchange = "hold-expiry";

    /// <summary>Where the expired messages are consumed.</summary>
    public const string Queue = "hold-expiry";

    /// <summary>The <c>type</c> property of the messages, to tell them apart in the management UI.</summary>
    public const string MessageType = "hold-expiry";

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>How long a message waits: the hold plus the margin, in whole seconds (rounded up).</summary>
    public static TimeSpan Delay(BookingSettings booking, RabbitMqSettings rabbitMq) =>
        TimeSpan.FromSeconds(Math.Ceiling((booking.HoldDuration + rabbitMq.HoldExpiryGrace).TotalSeconds));

    /// <summary>The waiting queue of this delay (see <see cref="Delay"/>).</summary>
    public static string WaitQueueName(TimeSpan delay) => $"{Queue}.wait.{(long)delay.TotalSeconds}s";

    /// <summary>Declares the exchange, the consumed queue and the waiting queue of this delay.</summary>
    public static async Task DeclareAsync(IChannel channel, TimeSpan delay, CancellationToken cancellationToken)
    {
        await channel.ExchangeDeclareAsync(
            Exchange, ExchangeType.Fanout, durable: true, autoDelete: false, cancellationToken: cancellationToken);
        await channel.QueueDeclareAsync(
            Queue, durable: true, exclusive: false, autoDelete: false, cancellationToken: cancellationToken);
        await channel.QueueBindAsync(Queue, Exchange, routingKey: string.Empty, cancellationToken: cancellationToken);

        await channel.QueueDeclareAsync(
            WaitQueueName(delay),
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: new Dictionary<string, object?>
            {
                ["x-message-ttl"] = (long)delay.TotalMilliseconds,
                ["x-dead-letter-exchange"] = Exchange
            },
            cancellationToken: cancellationToken);
    }
}

/// <summary>The body of a hold expiry message.</summary>
public sealed record HoldExpiryMessage(Guid BookingId);

/// <summary>Why a hold expiry message was lost (a fixed set, so it can tag a metric).</summary>
public static class HoldExpiryDropReasons
{
    public const string BufferFull = "buffer_full";
    public const string BrokerUnavailable = "broker_unavailable";
    public const string InvalidMessage = "invalid_message";
    public const string Failed = "failed";
}
