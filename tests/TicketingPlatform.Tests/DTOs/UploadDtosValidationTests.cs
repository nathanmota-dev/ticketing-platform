using System.ComponentModel.DataAnnotations;
using ticketing_platform.DTOs;

namespace TicketingPlatform.Tests.DTOs;

/// <summary>
/// The content types and size limit of the uploads are checked in the request (IValidatableObject), so the API
/// answers them as <c>InvalidParameters</c> with the field name.
/// </summary>
public class UploadDtosValidationTests
{
    private static List<ValidationResult> Validate(object request)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(request, new ValidationContext(request), results, validateAllProperties: true);
        return results;
    }

    private static CreateUploadRequest Image(string contentType = "image/png", long? size = 1024) => new()
    {
        ContentType = contentType,
        Size = size
    };

    [Theory]
    [InlineData("image/jpeg")]
    [InlineData("image/png")]
    [InlineData("image/webp")]
    public void IsValid_ForAcceptedImages(string contentType)
    {
        Assert.Empty(Validate(Image(contentType)));
    }

    [Fact]
    public void IsValid_AtExactly10MegaBytes()
    {
        Assert.Empty(Validate(Image(size: 10 * 1024 * 1024)));
    }

    [Theory]
    [InlineData("image/gif")]
    [InlineData("application/pdf")]
    [InlineData("IMAGE/PNG")]
    public void IsInvalid_ForOtherContentTypes(string contentType)
    {
        var error = Assert.Single(Validate(Image(contentType)));
        Assert.Equal([nameof(CreateUploadRequest.ContentType)], error.MemberNames);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10 * 1024 * 1024 + 1)]
    public void IsInvalid_WhenEmptyOrOver10MegaBytes(long size)
    {
        var error = Assert.Single(Validate(Image(size: size)));
        Assert.Equal([nameof(CreateUploadRequest.Size)], error.MemberNames);
    }

    [Fact]
    public void IsInvalid_WithoutContentTypeOrSize()
    {
        var errors = Validate(new CreateUploadRequest());

        Assert.Equal(
            [nameof(CreateUploadRequest.ContentType), nameof(CreateUploadRequest.Size)],
            errors.SelectMany(e => e.MemberNames).Order());
    }
}
