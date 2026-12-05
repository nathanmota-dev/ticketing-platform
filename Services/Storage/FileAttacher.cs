using ticketing_platform.Common;
using ticketing_platform.Services.Security;

namespace ticketing_platform.Services.Storage;

public sealed class FileAttacher(IFileStorage storage, ILogger<FileAttacher> logger) : IFileAttacher
{
    public async Task<ServiceResult<FileAttachment>> AttachAsync(
        string? currentKey, string? newKey, CurrentUser caller, CancellationToken cancellationToken = default)
    {
        newKey = string.IsNullOrWhiteSpace(newKey) ? null : newKey.Trim();

        if (newKey == currentKey)
        {
            return ServiceResult<FileAttachment>.Success(new FileAttachment(currentKey, () => Task.CompletedTask));
        }

        if (newKey is not null)
        {
            var check = await CheckAsync(newKey, caller, cancellationToken);
            if (check is { } error)
            {
                return ServiceResult<FileAttachment>.Failure(error);
            }
        }

        return ServiceResult<FileAttachment>.Success(new FileAttachment(newKey, () => DeleteUnusedAsync(currentKey)));
    }

    public FileAttachment Detach(string? currentKey) => new(null, () => DeleteUnusedAsync(currentKey));

    /// <summary>The error that refuses <paramref name="key"/>, or null when it can be attached.</summary>
    private async Task<ErrorCode?> CheckAsync(string key, CurrentUser caller, CancellationToken cancellationToken)
    {
        // Only the uploader's own files: anyone can read another resource's key in its public URL.
        if (!UploadPolicy.IsKeyOf(key, caller.UserId))
        {
            return ErrorCode.InvalidUpload;
        }

        StoredFileInfo? file;
        try
        {
            file = await storage.GetInfoAsync(key, cancellationToken);
        }
        catch (FileStorageNotConfiguredException e)
        {
            logger.LogWarning(e, "Upload of user {UserId} refused", caller.UserId);
            return ErrorCode.FileStorageNotConfigured;
        }
        catch (FileStorageException e)
        {
            logger.LogWarning(e, "File storage unavailable while checking an upload of user {UserId}", caller.UserId);
            return ErrorCode.FileStorageUnavailable;
        }

        // Not sent yet, or the URL expired before it was.
        if (file is null)
        {
            return ErrorCode.InvalidUpload;
        }

        if (file.Size > UploadPolicy.MaxBytes)
        {
            logger.LogWarning(
                "Upload of user {UserId} has {Size} bytes, over the limit of {MaxBytes}: deleting it",
                caller.UserId, file.Size, UploadPolicy.MaxBytes);
            await DeleteUnusedAsync(key);
            return ErrorCode.InvalidUpload;
        }

        // The content type is signed into the URL, so this only fails if the file came some other way.
        if (file.ContentType is null || !UploadPolicy.Extensions.ContainsKey(file.ContentType))
        {
            return ErrorCode.InvalidUpload;
        }

        return null;
    }

    private async Task DeleteUnusedAsync(string? key)
    {
        if (key is null)
        {
            return;
        }

        try
        {
            // Not the request's token: the change that made the file unused is already saved.
            await storage.DeleteAsync(key, CancellationToken.None);
        }
        catch (Exception e) when (e is FileStorageException or FileStorageNotConfiguredException)
        {
            logger.LogWarning(e, "Couldn't delete the unused file {Key}; it stays in the bucket", key);
        }
    }
}
