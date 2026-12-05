namespace ticketing_platform.Services.Storage;

/// <summary>
/// The S3-compatible bucket the uploads go to (section <c>Storage</c>): Cloudflare R2, with its own
/// bucket in development. See Docs/uploads.md.
/// </summary>
public sealed class FileStorageSettings
{
    public const string SectionName = "Storage";

    /// <summary>
    /// The S3 API endpoint, <c>https://&lt;account-id&gt;.r2.cloudflarestorage.com</c> on R2, without a path: the R2
    /// dashboard shows it with the bucket at the end, which goes in <see cref="Bucket"/> instead. The presigned upload
    /// URLs point here, so the browser must reach it.
    /// </summary>
    public string ServiceUrl { get; init; } = string.Empty;

    /// <summary>Signing region: <c>auto</c> for R2.</summary>
    public string Region { get; init; } = "auto";

    public string AccessKeyId { get; init; } = string.Empty;

    public string SecretAccessKey { get; init; } = string.Empty;

    public string Bucket { get; init; } = string.Empty;

    /// <summary>
    /// Where the bucket is read publicly, without signing: the bucket's public URL (<c>https://pub-xxx.r2.dev</c>)
    /// or its custom domain on R2. A file's URL is this plus its key.
    /// </summary>
    public string PublicBaseUrl { get; init; } = string.Empty;

    /// <summary>How long a presigned upload URL works. Reading a file never expires.</summary>
    public int UploadUrlMinutes { get; init; } = 10;

    /// <summary>
    /// Whether every required value is filled in, the URLs are absolute http(s) URLs and <see cref="ServiceUrl"/> has
    /// no path (a bucket there would put every file under another key than the public URL uses).
    /// </summary>
    public bool IsValid() =>
        IsHttpUrl(ServiceUrl) &&
        new Uri(ServiceUrl).AbsolutePath == "/" &&
        IsHttpUrl(PublicBaseUrl) &&
        !string.IsNullOrWhiteSpace(Region) &&
        !string.IsNullOrWhiteSpace(AccessKeyId) &&
        !string.IsNullOrWhiteSpace(SecretAccessKey) &&
        !string.IsNullOrWhiteSpace(Bucket) &&
        UploadUrlMinutes is >= 1 and <= 60;

    private static bool IsHttpUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
}
