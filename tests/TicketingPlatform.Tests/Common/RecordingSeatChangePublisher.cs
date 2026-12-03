using System.Collections.Concurrent;
using ticketing_platform.Services.SeatChanges;

namespace TicketingPlatform.Tests.Common;

/// <summary>Keeps every published seat change, for tests that run the real services.</summary>
public sealed class RecordingSeatChangePublisher : ISeatChangePublisher
{
    private readonly ConcurrentQueue<SeatChange> _published = new();

    public IReadOnlyList<SeatChange> Published => _published.ToArray();

    public void Publish(SeatChange change) => _published.Enqueue(change);
}
