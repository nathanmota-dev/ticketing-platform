namespace ticketing_platform.Services.Security;

/// <summary>
/// The <c>Cors</c> section of the configuration: the front-ends, on other sites, that may call the API from the
/// browser with the session cookie. Empty by default, so no other site can.
/// </summary>
public sealed class CorsSettings
{
    public const string SectionName = "Cors";

    /// <summary>
    /// Origins such as <c>https://app.example.com</c> (scheme, host and port; no path). A wildcard is not accepted:
    /// the browser only sends the cookie to an origin listed by name.
    /// </summary>
    public string[] AllowedOrigins { get; init; } = [];

    /// <summary>Whether every origin is an http(s) origin with no path, query or wildcard.</summary>
    public bool IsValid() => AllowedOrigins.All(origin => Normalize(origin) is not null);

    /// <summary>The allowed origins in the form the browser sends them in the <c>Origin</c> header.</summary>
    public string[] NormalizedOrigins() => AllowedOrigins.Select(Normalize).OfType<string>().Distinct().ToArray();

    /// <summary>Whether <paramref name="origin"/> (an <c>Origin</c> header) is one of the allowed origins.</summary>
    public bool Allows(string origin) =>
        Normalize(origin) is { } normalized && NormalizedOrigins().Contains(normalized);

    /// <summary>
    /// <c>scheme://host[:port]</c> in lower case without the default port, or null when <paramref name="origin"/>
    /// isn't an http(s) origin (a path, a query, credentials, <c>*</c> or <c>null</c>).
    /// </summary>
    public static string? Normalize(string origin)
    {
        if (!Uri.TryCreate(origin.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) ||
            uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.UserInfo.Length > 0 ||
            uri.Host.Contains('*'))
        {
            return null;
        }

        return uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
    }
}
