using ticketing_platform.Services.Storage;

namespace TicketingPlatform.Tests.Services.Storage;

public class UploadPolicyTests
{
    private static readonly Guid UploaderId = Guid.NewGuid();

    [Theory]
    [InlineData("image/jpeg", "jpg")]
    [InlineData("image/png", "png")]
    [InlineData("image/webp", "webp")]
    public void NewKey_PutsTheFileInTheUploadersFolder_WithTheExtensionOfItsContentType(string contentType, string extension)
    {
        var key = UploadPolicy.NewKey(UploaderId, contentType);

        Assert.StartsWith($"uploads/{UploaderId:D}/", key);
        Assert.EndsWith($".{extension}", key);
        Assert.True(UploadPolicy.IsKeyOf(key, UploaderId));
    }

    [Fact]
    public void NewKey_IsDifferentEveryTime()
    {
        Assert.NotEqual(UploadPolicy.NewKey(UploaderId, "image/png"), UploadPolicy.NewKey(UploaderId, "image/png"));
    }

    [Fact]
    public void IsKeyOf_IsFalse_ForAnotherUploadersKey()
    {
        var key = UploadPolicy.NewKey(Guid.NewGuid(), "image/png");

        Assert.False(UploadPolicy.IsKeyOf(key, UploaderId));
    }

    [Theory]
    [InlineData("uploads/{0}/not-a-guid.png")]
    [InlineData("uploads/{0}/0197a1b2-0000-7000-8000-000000000001.gif")]
    [InlineData("uploads/{0}/0197a1b2-0000-7000-8000-000000000001")]
    [InlineData("uploads/{0}/../0197a1b2-0000-7000-8000-000000000001.png")]
    [InlineData("uploads/{0}/sub/0197a1b2-0000-7000-8000-000000000001.png")]
    [InlineData("other/{0}/0197a1b2-0000-7000-8000-000000000001.png")]
    [InlineData("/uploads/{0}/0197a1b2-0000-7000-8000-000000000001.png")]
    public void IsKeyOf_IsFalse_ForKeysNotMadeByNewKey(string format)
    {
        Assert.False(UploadPolicy.IsKeyOf(string.Format(format, UploaderId), UploaderId));
    }

    [Fact]
    public void AcceptsImagesUpTo10MegaBytes()
    {
        Assert.Equal(10 * 1024 * 1024, UploadPolicy.MaxBytes);
        Assert.Equal(["image/jpeg", "image/png", "image/webp"], UploadPolicy.Extensions.Keys.Order());
    }
}
