namespace ticketing_platform.Services.Security;

/// <summary>
/// The <c>Auth</c> section of the configuration. Every field is optional.
/// </summary>
public class AuthSettings
{
    public const string SectionName = "Auth";

    /// <summary>How long a session lasts after login. Absolute: using the session doesn't extend it.</summary>
    public TimeSpan SessionLifetime { get; init; } = TimeSpan.FromDays(3);

    /// <summary>
    /// The session cookie's <c>SameSite</c>. <c>Lax</c> when the front-end is on the API's site; <c>None</c> when it's on
    /// another site (listed in <c>Cors:AllowedOrigins</c>), or the browser doesn't send the cookie on its calls. <c>None</c>
    /// needs https, so it doesn't work on plain http in development.
    /// </summary>
    public SameSiteMode CookieSameSite { get; init; } = SameSiteMode.Lax;
}
