namespace ticketing_platform.Services.SeatChanges;

/// <summary>
/// Sends a seat change to every API instance, which streams it to the clients watching the event. Called after the
/// database commit. Best effort: it never throws and never waits on the network, so a broker that's down doesn't fail
/// the reserve or the cancel (the client reloads the seat map when it reconnects). With <c>Features:RabbitMq</c> off
/// it's <see cref="InMemorySeatChangePublisher"/> (one instance); with it on, <see cref="RabbitMqSeatChangePublisher"/>.
/// </summary>
public interface ISeatChangePublisher
{
    void Publish(SeatChange change);
}
