namespace ticketing_platform.Services.Storage;

/// <summary>
/// A bucket of files that the browser writes to with presigned URLs. Knows nothing about what the files are:
/// <see cref="UploadPolicy"/> holds the rules. Every method throws <see cref="FileStorageNotConfiguredException"/>
/// when the <c>Storage</c> section is missing or invalid, and <see cref="FileStorageException"/> when the bucket
/// can't be reached; everything else is a bug.
/// </summary>
public interface IFileStorage
{
    /// <summary>
    /// A URL that accepts one <c>PUT</c> of <paramref name="key"/> until it expires. The <c>Content-Type</c> is part of
    /// the signature, so the upload must send exactly <paramref name="contentType"/>. Computed locally, no network call.
    /// </summary>
    PresignedUpload CreateUploadUrl(string key, string contentType);

    /// <summary>The size and content type of a stored file, or null when it doesn't exist.</summary>
    Task<StoredFileInfo?> GetInfoAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Deletes a file. Deleting a file that doesn't exist isn't an error.</summary>
    Task DeleteAsync(string key, CancellationToken cancellationToken = default);
}

/// <summary>A presigned upload URL and the moment it stops working.</summary>
public sealed record PresignedUpload(string Url, DateTime ExpiresAt);

/// <summary>What the storage knows about a stored file.</summary>
public sealed record StoredFileInfo(long Size, string? ContentType);

/// <summary>The storage couldn't be reached or answered with a server error. Nothing changed there; try again.</summary>
public sealed class FileStorageException(string message, Exception innerException) : Exception(message, innerException);

/// <summary>
/// The <c>Storage</c> section is missing or invalid, so this instance has no storage (a local run or a load test).
/// Only the uploads fail; the rest of the API works.
/// </summary>
public sealed class FileStorageNotConfiguredException()
    : Exception("The Storage section is missing or invalid; uploads are off. See Docs/uploads.md.");
