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

    /// <summary>Reads the section, or every flag off without it.</summary>
    public static FeatureSettings From(IConfiguration configuration) =>
        configuration.GetSection(SectionName).Get<FeatureSettings>() ?? new FeatureSettings();
}
