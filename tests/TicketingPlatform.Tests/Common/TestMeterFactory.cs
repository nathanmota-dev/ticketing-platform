using System.Diagnostics.Metrics;

namespace TicketingPlatform.Tests.Common;

/// <summary>
/// An <see cref="IMeterFactory"/> for tests. Its meters are scoped to it, so a <c>MetricCollector</c> built with this
/// factory only sees the measurements of its own test, even when tests run in parallel.
/// </summary>
public sealed class TestMeterFactory : IMeterFactory
{
    private readonly List<Meter> _meters = [];

    public Meter Create(MeterOptions options)
    {
        var meter = new Meter(options.Name, options.Version, options.Tags, scope: this);
        _meters.Add(meter);
        return meter;
    }

    public void Dispose()
    {
        foreach (var meter in _meters)
        {
            meter.Dispose();
        }

        _meters.Clear();
    }
}
