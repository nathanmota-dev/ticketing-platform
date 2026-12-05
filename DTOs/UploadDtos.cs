using System.ComponentModel.DataAnnotations;
using ticketing_platform.Services.Storage;

namespace ticketing_platform.DTOs;

/// <summary>
/// Body of <c>POST /api/uploads</c>: the image the client is about to send.
/// </summary>
public sealed class CreateUploadRequest : IValidatableObject
{
    /// <summary>
    /// The file's MIME type: <c>image/jpeg</c>, <c>image/png</c> or <c>image/webp</c>. The upload must send this same
    /// <c>Content-Type</c>.
    /// </summary>
    /// <example>image/png</example>
    [Required, StringLength(100)]
    public string ContentType { get; init; } = string.Empty;

    /// <summary>The file's size in bytes, up to 10 MB (10485760).</summary>
    /// <example>2481152</example>
    [Required]
    public long? Size { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        // Missing fields are already reported by [Required].
        if (!string.IsNullOrEmpty(ContentType) && !UploadPolicy.Extensions.ContainsKey(ContentType))
        {
            yield return new ValidationResult(
                $"Accepted content types: {string.Join(", ", UploadPolicy.Extensions.Keys)}.", [nameof(ContentType)]);
        }

        if (Size is not null && (Size < 1 || Size > UploadPolicy.MaxBytes))
        {
            yield return new ValidationResult(
                $"The file must have between 1 and {UploadPolicy.MaxBytes} bytes.", [nameof(Size)]);
        }
    }
}

/// <summary>
/// Where to send the file. The client sends it with <c>PUT {uploadUrl}</c>, the file as the body and the
/// <c>Content-Type</c> of the request, then passes <c>key</c> to the resource that uses it (e.g. <c>flyerKey</c> of an event).
/// </summary>
public sealed class UploadUrlResponse
{
    /// <summary>Presigned URL that accepts one <c>PUT</c> of the file until <see cref="ExpiresAt"/>.</summary>
    public required string UploadUrl { get; init; }

    /// <summary>The file's key, to attach it to a resource.</summary>
    /// <example>uploads/0197a1b2-0000-7000-8000-000000000000/0197a1b2-0000-7000-8000-000000000001.png</example>
    public required string Key { get; init; }

    /// <summary>UTC. After it, ask for a new URL.</summary>
    public required DateTime ExpiresAt { get; init; }
}
