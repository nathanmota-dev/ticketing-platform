using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ticketing_platform.Common.Telemetry;
using ticketing_platform.DTOs;
using ticketing_platform.Services.SeatChanges;
using TicketingPlatform.Tests.Common;

namespace TicketingPlatform.Tests.Services.SeatChanges;

/// <summary>
/// RabbitMQ down never fails a reserve: the publisher only fills a bounded buffer, and the workers start and stop
/// without a broker. The broker itself is exercised in Integration/RabbitMqSeatChangesTests.
/// </summary>
public class RabbitMqSeatChangePublisherTests : IDisposable
{
    private readonly TestMeterFactory _meterFactory = new();
    private readonly TicketingMetrics _metrics;

    /// <summary>Nothing listens on port 1, so every connection attempt fails at once.</summary>
    private static readonly IOptions<RabbitMqSettings> NoBroker =
        Options.Create(new RabbitMqSettings { Host = "127.0.0.1", Port = 1 });

    public RabbitMqSeatChangePublisherTests()
    {
        _metrics = new TicketingMetrics(_meterFactory);
    }

    public void Dispose() => _meterFactory.Dispose();

    private MetricCollector<long> Counter(string name) => new(_meterFactory, TicketingMetrics.MeterName, name);

    private static SeatChange Change() =>
        new(Guid.NewGuid(), DateTime.UtcNow,
            [new SeatChangeItem(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), SeatAvailability.Taken)]);

    [Fact]
    public void Publish_DropsAndCounts_WhenTheBufferIsFull()
    {
        var publisher = new RabbitMqSeatChangePublisher(_metrics);
        using var published = Counter("ticketing.seat_changes.published");
        using var dropped = Counter("ticketing.seat_changes.dropped");

        for (var i = 0; i < RabbitMqSeatChangePublisher.BufferSize + 3; i++)
        {
            publisher.Publish(Change());
        }

        Assert.Equal(RabbitMqSeatChangePublisher.BufferSize, published.GetMeasurementSnapshot().Sum(m => m.Value));
        var drops = dropped.GetMeasurementSnapshot();
        Assert.Equal(3, drops.Count);
        Assert.All(drops, d => Assert.Equal(SeatChangeDropReasons.BufferFull, d.Tags["reason"]));
        Assert.Equal(RabbitMqSeatChangePublisher.BufferSize, publisher.Pending.Count);
    }

    [Fact]
    public async Task Workers_StartAndStop_WithoutABroker()
    {
        var publisher = new RabbitMqSeatChangePublisher(_metrics);
        var hub = new SeatChangeHub(_metrics, NullLogger<SeatChangeHub>.Instance);
        var forwarder = new SeatChangeForwarder(publisher, NoBroker, _metrics, NullLogger<SeatChangeForwarder>.Instance);
        var consumer = new SeatChangeConsumer(hub, NoBroker, _metrics, NullLogger<SeatChangeConsumer>.Instance);

        // The API starts: the workers keep retrying in the background instead of failing the host.
        await forwarder.StartAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        await consumer.StartAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        publisher.Publish(Change());
        await Task.Delay(1500);
        Assert.False(consumer.Consuming.IsCompleted);
        Assert.False(forwarder.ExecuteTask!.IsCompleted);

        await forwarder.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        await consumer.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(forwarder.ExecuteTask.IsCompletedSuccessfully);
        Assert.True(consumer.ExecuteTask!.IsCompletedSuccessfully);
    }
}
