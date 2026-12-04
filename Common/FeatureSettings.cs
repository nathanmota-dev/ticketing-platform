namespace ticketing_platform.Common;

/// <summary>
/// The <c>Features</c> section of the configuration: switches read once, when the API starts, to choose what goes into
/// dependency injection. Nothing changes while the API runs. Every flag is off when missing. See <c>Docs/deploy.md</c>.
/// </summary>
public sealed class FeatureSettings
{
    public const string SectionName = "Features";

    /// <summary>Caches the public event reads (details and list) in Redis, in front of the database.</summary>
    public bool Cache { get; init; }

    /// <summary>
    /// Sends the seat changes to every API instance through a RabbitMQ fanout exchange (one queue per instance), and
    /// expires the holds when they run out through a waiting queue with a TTL and a dead-letter exchange. Off, the seat
    /// changes only reach the SSE clients of the instance that made them (enough with one instance), and the holds
    /// only expire lazily.
    /// </summary>
    public bool RabbitMq { get; init; }

    /// <summary>
    /// Puts the virtual waiting queue in Redis in front of the reserve: at most <c>WaitingQueue:MaxActiveBuyers</c>
    /// users reserve at once, and the rest wait in line. Off, everyone is admitted.
    /// </summary>
    public bool WaitingQueue { get; init; }

    /// <summary>Reads the section, or every flag off without it.</summary>
    public static FeatureSettings From(IConfiguration configuration) =>
        configuration.GetSection(SectionName).Get<FeatureSettings>() ?? new FeatureSettings();
}
