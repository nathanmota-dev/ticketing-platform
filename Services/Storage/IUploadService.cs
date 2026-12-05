using ticketing_platform.Common;
using ticketing_platform.DTOs;
using ticketing_platform.Services.Security;

namespace ticketing_platform.Services.Storage;

/// <summary>
/// Hands out presigned upload URLs (<c>POST /api/uploads</c>). The client sends the file straight to the storage and
/// then passes the key to the resource that uses it, which attaches it with <see cref="IFileAttacher"/>. The API
/// never receives the file itself.
/// </summary>
public interface IUploadService
{
    /// <summary>
    /// A presigned URL for one image of <paramref name="caller"/>. The request was already validated against
    /// <see cref="UploadPolicy"/>. Fails with <see cref="ErrorCode.FileStorageNotConfigured"/>.
    /// </summary>
    ServiceResult<UploadUrlResponse> CreateUploadUrl(CurrentUser caller, CreateUploadRequest request);
}
