using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ticketing_platform.Common;
using ticketing_platform.DTOs;
using ticketing_platform.Services.Security;
using ticketing_platform.Services.Storage;

namespace ticketing_platform.Controllers;

/// <summary>
/// Files sent straight from the client to the storage with presigned URLs (an event's flyer today). The API never
/// receives the file: it hands out the URL, and the resource that uses the file checks it when it gets its key.
/// </summary>
[Route("api/uploads")]
[Tags("Uploads")]
public sealed class UploadsController(IUploadService uploadService) : ApiControllerBase
{
    /// <summary>
    /// Creates a presigned URL to upload one file. Send it with <c>PUT {uploadUrl}</c> before <c>expiresAt</c>, the
    /// file as the body and the same <c>Content-Type</c>; then pass <c>key</c> to the resource (e.g. <c>flyerKey</c> in
    /// <c>POST /api/events</c> or <c>PUT /api/events/{id}</c>). The file is public once attached, at a URL that never expires.
    /// </summary>
    /// <param name="request">The content type and size of the image.</param>
    /// <response code="200">Where to send the file, and its key.</response>
    /// <response code="400">Invalid fields, such as a content type other than JPEG, PNG or WebP, or a file over 10 MB (<c>InvalidParameters</c>).</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    /// <response code="403">The logged-in user isn't an admin or organizer (<c>Forbidden</c>).</response>
    /// <response code="503">This server has no file storage configured (<c>FileStorageNotConfigured</c>).</response>
    [HttpPost]
    [Authorize(Policy = AuthorizationPolicies.AdminOrOrganizer)]
    [ProducesResponseType<UploadUrlResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status503ServiceUnavailable)]
    public ActionResult<UploadUrlResponse> Create([FromBody] CreateUploadRequest request)
    {
        if (SessionClaims.GetCurrentUser(User) is not { } caller)
        {
            return Error(ErrorCode.Unauthorized);
        }

        var result = uploadService.CreateUploadUrl(caller, request);
        return FromResult(result, upload => Ok(upload));
    }
}
