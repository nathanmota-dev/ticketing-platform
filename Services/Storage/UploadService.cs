using ticketing_platform.Common;
using ticketing_platform.DTOs;
using ticketing_platform.Services.Security;

namespace ticketing_platform.Services.Storage;

public sealed class UploadService(IFileStorage storage, ILogger<UploadService> logger) : IUploadService
{
    public ServiceResult<UploadUrlResponse> CreateUploadUrl(CurrentUser caller, CreateUploadRequest request)
    {
        var key = UploadPolicy.NewKey(caller.UserId, request.ContentType);

        PresignedUpload upload;
        try
        {
            upload = storage.CreateUploadUrl(key, request.ContentType);
        }
        catch (FileStorageNotConfiguredException e)
        {
            logger.LogWarning(e, "Upload URL refused to user {UserId}", caller.UserId);
            return ServiceResult<UploadUrlResponse>.Failure(ErrorCode.FileStorageNotConfigured);
        }

        logger.LogInformation("Upload URL created for user {UserId}", caller.UserId);

        return ServiceResult<UploadUrlResponse>.Success(
            new UploadUrlResponse { UploadUrl = upload.Url, Key = key, ExpiresAt = upload.ExpiresAt });
    }
}
