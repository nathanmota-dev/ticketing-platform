namespace ticketing_platform.Services.Payments;

/// <summary>
/// The <c>Stripe</c> section of the configuration. Every key is required; the API doesn't start without them.
/// In development the <see cref="WebhookSecret"/> is the one <c>stripe listen</c> prints. See <c>Docs/pagamentos.md</c>.
/// </summary>
public sealed class StripeSettings
{
    public const string SectionName = "Stripe";

    /// <summary><c>pk_...</c>, sent to the front end.</summary>
    public string PublishableKey { get; init; } = string.Empty;

    /// <summary><c>sk_...</c>, only used by the API.</summary>
    public string SecretKey { get; init; } = string.Empty;

    /// <summary><c>whsec_...</c>, verifies the webhook signature.</summary>
    public string WebhookSecret { get; init; } = string.Empty;

    /// <summary>Whether each key is filled in with the prefix Stripe gives it.</summary>
    public bool IsValid() =>
        PublishableKey.StartsWith("pk_", StringComparison.Ordinal) &&
        SecretKey.StartsWith("sk_", StringComparison.Ordinal) &&
        WebhookSecret.StartsWith("whsec_", StringComparison.Ordinal);
}
