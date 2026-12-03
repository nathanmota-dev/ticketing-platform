using ticketing_platform.Common.Telemetry;

namespace ticketing_platform.Services.SeatChanges;

/// <summary>
/// Hands the change straight to this instance's SSE clients. Enough with one instance (the <c>demo</c> deploy, without
/// RabbitMQ); with several, the clients of the other instances wouldn't see it.
/// </summary>
public sealed class InMemorySeatChangePublisher(SeatChangeHub hub, TicketingMetrics metrics) : ISeatChangePublisher
{
    public void Publish(SeatChange change)
    {
        metrics.SeatChangePublished();
        hub.Dispatch(change);
    }
}
