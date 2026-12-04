namespace ticketing_platform.Services.WaitingQueue;

/// <summary>
/// The <c>WaitingQueue</c> section of the configuration, used when <c>Features:WaitingQueue</c> is on. Every field is
/// optional. See <c>Docs/fila-virtual.md</c>.
/// </summary>
public sealed class WaitingQueueSettings
{
    public const string SectionName = "WaitingQueue";

    /// <summary>
    /// How many users hold a pass at once, across every API instance. It caps the buyers hitting the database: start
    /// from the connections the database takes (the Npgsql pool is 100 per instance by default) and tune it with the
    /// load test.
    /// </summary>
    public int MaxActiveBuyers { get; init; } = 100;

    /// <summary>How long a pass lasts. At least <c>Bookings:HoldMinutes</c>, so a reserve made with it can be paid.</summary>
    public int PassMinutes { get; init; } = 15;

    /// <summary>A waiting user who doesn't poll for this long loses their place (they closed the page).</summary>
    public int IdleSeconds { get; init; } = 60;

    /// <summary>How often the client should poll its place while waiting. Well below <see cref="IdleSeconds"/>.</summary>
    public int PollSeconds { get; init; } = 5;

    public TimeSpan PassDuration => TimeSpan.FromMinutes(PassMinutes);

    public TimeSpan IdleTimeout => TimeSpan.FromSeconds(IdleSeconds);

    /// <summary>Whether every field is positive and a waiting user polls at least twice before being dropped.</summary>
    public bool IsValid() =>
        MaxActiveBuyers > 0 && PassMinutes > 0 && PollSeconds > 0 && IdleSeconds >= 2 * PollSeconds;
}
