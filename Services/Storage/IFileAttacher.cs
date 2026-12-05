using ticketing_platform.Common;
using ticketing_platform.Services.Security;

namespace ticketing_platform.Services.Storage;

/// <summary>
/// Attaches an uploaded file to a resource that keeps its key (an event's flyer today). The resource calls
/// <see cref="AttachAsync"/> before its save, stores <see cref="FileAttachment.Key"/>, and calls
/// <see cref="FileAttachment.CommitAsync"/> after the save, which deletes the file it no longer uses.
/// </summary>
public interface IFileAttacher
{
    /// <summary>
    /// Changes the resource's file from <paramref name="currentKey"/> to <paramref name="newKey"/> (blank means no
    /// file). The same key keeps the file without any check, so it works without storage. A new key must be an image
    /// <paramref name="caller"/> uploaded, already in the storage and within <see cref="UploadPolicy"/>; one over the
    /// size limit is deleted. Fails with <see cref="ErrorCode.InvalidUpload"/>,
    /// <see cref="ErrorCode.FileStorageUnavailable"/> or <see cref="ErrorCode.FileStorageNotConfigured"/>.
    /// </summary>
    Task<ServiceResult<FileAttachment>> AttachAsync(
        string? currentKey, string? newKey, CurrentUser caller, CancellationToken cancellationToken = default);

    /// <summary>Removes the resource's file: commit after the save to delete it. Never fails.</summary>
    FileAttachment Detach(string? currentKey);
}

/// <summary>
/// The file a resource keeps after <see cref="IFileAttacher.AttachAsync"/> or <see cref="IFileAttacher.Detach"/>.
/// </summary>
/// <param name="key">The key to store, or null for no file.</param>
/// <param name="commit">Deletes the file the resource stopped using.</param>
public sealed class FileAttachment(string? key, Func<Task> commit)
{
    public string? Key { get; } = key;

    /// <summary>
    /// Call it only after the resource is saved: if the save fails, the resource still points to its old file. Best
    /// effort: a file that can't be deleted is logged and left in the bucket, never thrown.
    /// </summary>
    public Task CommitAsync() => commit();
}
