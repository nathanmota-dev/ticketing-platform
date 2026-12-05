using ticketing_platform.Services.Storage;

namespace TicketingPlatform.Tests.Services.Storage;

public class FileStorageSettingsTests
{
    private static FileStorageSettings Valid(
        string serviceUrl = "https://account.r2.cloudflarestorage.com",
        string publicBaseUrl = "https://pub-123.r2.dev",
        string bucket = "ticketing",
        string accessKeyId = "key",
        int uploadUrlMinutes = 10) => new()
        {
            ServiceUrl = serviceUrl,
            PublicBaseUrl = publicBaseUrl,
            Region = "auto",
            AccessKeyId = accessKeyId,
            SecretAccessKey = "secret",
            Bucket = bucket,
            UploadUrlMinutes = uploadUrlMinutes
        };

    [Fact]
    public void IsValid_ForR2AndForALocalHttpEndpoint()
    {
        Assert.True(Valid().IsValid());
        Assert.True(Valid("http://localhost:9000", "http://localhost:9000/ticketing").IsValid());
    }

    [Fact]
    public void IsValid_IsFalse_WhenTheSectionIsMissing()
    {
        Assert.False(new FileStorageSettings().IsValid());
    }

    [Theory]
    [InlineData("account.r2.cloudflarestorage.com", "https://pub-123.r2.dev")]
    [InlineData("https://account.r2.cloudflarestorage.com", "")]
    [InlineData("ftp://account.r2.cloudflarestorage.com", "https://pub-123.r2.dev")]
    public void IsValid_IsFalse_WithoutAbsoluteHttpUrls(string serviceUrl, string publicBaseUrl)
    {
        Assert.False(Valid(serviceUrl, publicBaseUrl).IsValid());
    }

    [Theory]
    [InlineData("https://account.r2.cloudflarestorage.com/ticketing")]
    [InlineData("https://account.r2.cloudflarestorage.com/ticketing/")]
    public void IsValid_IsFalse_WhenTheServiceUrlHasTheBucketInThePath(string serviceUrl)
    {
        Assert.False(Valid(serviceUrl).IsValid());
    }

    [Fact]
    public void IsValid_AcceptsATrailingSlashOnTheServiceUrl()
    {
        Assert.True(Valid("https://account.r2.cloudflarestorage.com/").IsValid());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(61)]
    public void IsValid_IsFalse_WhenTheUploadUrlLifetimeIsOutOfRange(int minutes)
    {
        Assert.False(Valid(uploadUrlMinutes: minutes).IsValid());
    }

    [Fact]
    public void IsValid_IsFalse_WithoutBucketOrCredentials()
    {
        Assert.False(Valid(bucket: " ").IsValid());
        Assert.False(Valid(accessKeyId: "").IsValid());
    }
}
