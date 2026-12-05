using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ticketing_platform.Common;
using ticketing_platform.DTOs;
using ticketing_platform.Services.Security;
using ticketing_platform.Services.Storage;

namespace TicketingPlatform.Tests.Services.Storage;

public class UploadServiceTests
{
    private static readonly CurrentUser Organizer = new(Guid.NewGuid(), IsAdmin: false);
    private static readonly CreateUploadRequest Request = new() { ContentType = "image/webp", Size = 1024 };

    private readonly Mock<IFileStorage> _storage = new();
    private readonly UploadService _service;

    public UploadServiceTests()
    {
        _service = new UploadService(_storage.Object, NullLogger<UploadService>.Instance);
    }

    [Fact]
    public void CreateUploadUrl_SignsANewKeyOfTheCaller_WithTheContentType()
    {
        var expiresAt = new DateTime(2026, 12, 4, 12, 10, 0, DateTimeKind.Utc);
        string? signedKey = null;
        _storage
            .Setup(s => s.CreateUploadUrl(It.IsAny<string>(), "image/webp"))
            .Callback<string, string>((key, _) => signedKey = key)
            .Returns(new PresignedUpload("https://bucket.example.com/signed", expiresAt));

        var result = _service.CreateUploadUrl(Organizer, Request);

        Assert.True(result.IsSuccess);
        Assert.Equal("https://bucket.example.com/signed", result.Data!.UploadUrl);
        Assert.Equal(signedKey, result.Data.Key);
        Assert.Equal(expiresAt, result.Data.ExpiresAt);
        Assert.True(UploadPolicy.IsKeyOf(result.Data.Key, Organizer.UserId));
        Assert.EndsWith(".webp", result.Data.Key);
    }

    [Fact]
    public void CreateUploadUrl_FailsWithFileStorageNotConfigured_WithoutTheStorageSection()
    {
        _storage
            .Setup(s => s.CreateUploadUrl(It.IsAny<string>(), It.IsAny<string>()))
            .Throws(new FileStorageNotConfiguredException());

        var result = _service.CreateUploadUrl(Organizer, Request);

        Assert.Equal(ErrorCode.FileStorageNotConfigured, result.Error);
    }
}
