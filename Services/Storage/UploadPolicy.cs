namespace ticketing_platform.Services.Storage;

/// <summary>
/// The rules of every upload: images only (JPEG, PNG or WebP) up to 10 MB, under a key that names the uploader.
/// </summary>
public static class UploadPolicy
{
    public const long MaxBytes = 10 * 1024 * 1024;

    private const string Folder = "uploads";

    /// <summary>The accepted content types and the file extension each one gets.</summary>
    public static readonly IReadOnlyDictionary<string, string> Extensions = new Dictionary<string, string>
    {
        ["image/jpeg"] = "jpg",
        ["image/png"] = "png",
        ["image/webp"] = "webp"
    };

    /// <summary>
    /// A new key for a file of <paramref name="contentType"/> uploaded by <paramref name="uploaderId"/>:
    /// <c>uploads/{uploaderId}/{random id}.{extension}</c>. The uploader in the key is what stops someone from
    /// attaching another user's file (see <see cref="IsKeyOf"/>).
    /// </summary>
    public static string NewKey(Guid uploaderId, string contentType) =>
        $"{Folder}/{uploaderId:D}/{Guid.CreateVersion7():D}.{Extensions[contentType]}";

    /// <summary>Whether <paramref name="key"/> has the shape of <see cref="NewKey"/> for this uploader.</summary>
    public static bool IsKeyOf(string key, Guid uploaderId)
    {
        var prefix = $"{Folder}/{uploaderId:D}/";
        if (!key.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var name = key[prefix.Length..];
        var dot = name.IndexOf('.');

        return dot > 0
            && Guid.TryParseExact(name[..dot], "D", out _)
            && Extensions.Values.Contains(name[(dot + 1)..]);
    }
}
