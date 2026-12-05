using Microsoft.Extensions.Options;
using ticketing_platform.Services.Storage;

namespace TicketingPlatform.Tests.Services.Storage;

public class PublicFileUrlsTests
{
    private static PublicFileUrls Urls(string publicBaseUrl) => new(Options.Create(new FileStorageSettings
    {
        ServiceUrl = "https://account.r2.cloudflarestorage.com",
        PublicBaseUrl = publicBaseUrl,
        AccessKeyId = "key",
        SecretAccessKey = "secret",
        Bucket = "ticketing"
    }));

    [Theory]
    [InlineData("https://pub-123.r2.dev")]
    [InlineData("https://pub-123.r2.dev/")]
    public void GetPublicUrl_IsTheBaseUrlPlusTheKey(string publicBaseUrl)
    {
        Assert.Equal(
            "https://pub-123.r2.dev/uploads/a/b.png",
            Urls(publicBaseUrl).GetPublicUrl("uploads/a/b.png"));
    }

    [Fact]
    public void GetPublicUrl_EscapesEachSegmentOfTheKey()
    {
        Assert.Equal("https://pub-123.r2.dev/uploads/a%20b/c%3F.png", Urls("https://pub-123.r2.dev").GetPublicUrl("uploads/a b/c?.png"));
    }

    [Fact]
    public void GetPublicUrl_IsNull_WithoutAKey()
    {
        Assert.Null(Urls("https://pub-123.r2.dev").GetPublicUrl(null));
    }

    [Fact]
    public void GetPublicUrl_IsNull_WithoutTheStorageSection()
    {
        var urls = new PublicFileUrls(Options.Create(new FileStorageSettings()));

        Assert.Null(urls.GetPublicUrl("uploads/a/b.png"));
    }
}
