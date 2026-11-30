namespace ticketing_platform.Services.Security;

/// <summary>
/// The <c>Auth</c> section of the configuration. Every field is optional.
/// </summary>
public class AuthSettings
{
    public const string SectionName = "Auth";

    /// <summary>How long a session lasts after login. Absolute: using the session doesn't extend it.</summary>
    public TimeSpan SessionLifetime { get; init; } = TimeSpan.FromDays(3);
}
