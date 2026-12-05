namespace ticketing_platform.Services.Storage;

/// <summary>The public URLs of stored files, for the responses of the resources that keep their keys.</summary>
public interface IFileUrls
{
    /// <summary>
    /// The public URL of <paramref name="key"/>. It never expires, so it can be cached by Redis and the CDN. Null for no
    /// key, or when the <c>Storage</c> section is missing or invalid.
    /// </summary>
    string? GetPublicUrl(string? key);
}

/// <summary><see cref="IFileUrls"/> on the bucket's public URL (<see cref="FileStorageSettings.PublicBaseUrl"/>).</summary>
public sealed class PublicFileUrls(Microsoft.Extensions.Options.IOptions<FileStorageSettings> options) : IFileUrls
{
    private readonly string? _baseUrl = options.Value.IsValid() ? options.Value.PublicBaseUrl.TrimEnd('/') : null;

    public string? GetPublicUrl(string? key) =>
        key is null || _baseUrl is null
            ? null
            : $"{_baseUrl}/{string.Join('/', key.Split('/').Select(Uri.EscapeDataString))}";
}
