namespace ticketing_platform.Services;

/// <summary>
/// The <c>Tickets</c> section of the configuration. Every field is optional.
/// </summary>
public sealed class TicketSettings
{
    public const string SectionName = "Tickets";

    /// <summary>Stripe's smallest charge in BRL. <see cref="MinPrice"/> can't be set below it.</summary>
    public const decimal ProviderMinimumCharge = 0.50m;

    /// <summary>
    /// The lowest price of a ticket batch. Every ticket costs at least this much, so every booking reaches Stripe's
    /// minimum charge.
    /// </summary>
    public decimal MinPrice { get; init; } = 1.00m;
}
