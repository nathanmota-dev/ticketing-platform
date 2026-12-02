namespace ticketing_platform.Services;

/// <summary>
/// The <c>Bookings</c> section of the configuration. Every field is optional.
/// </summary>
public sealed class BookingSettings
{
    public const string SectionName = "Bookings";

    /// <summary>The shortest hold allowed: the checkout needs a minute left, and a Pix code lasts at least 60 s.</summary>
    public const int MinHoldMinutes = 2;

    /// <summary>How many minutes a reserve holds the tickets before they go back on sale.</summary>
    public int HoldMinutes { get; init; } = 10;

    /// <summary>The hold as a <see cref="TimeSpan"/>.</summary>
    public TimeSpan HoldDuration => TimeSpan.FromMinutes(HoldMinutes);
}
