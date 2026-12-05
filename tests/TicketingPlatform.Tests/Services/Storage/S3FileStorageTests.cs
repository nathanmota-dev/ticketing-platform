using Microsoft.Extensions.Options;
using ticketing_platform.Services.Storage;

namespace TicketingPlatform.Tests.Services.Storage;

/// <summary>
/// Only the missing configuration: the calls to the bucket are tested by hand against the R2 dev bucket
/// (Docs/uploads.md).
/// </summary>
public class S3FileStorageTests
{
    private static S3FileStorage Unconfigured() => new(Options.Create(new FileStorageSettings()), TimeProvider.System);

    [Fact]
    public void IsCreated_WithoutTheStorageSection()
    {
        using var storage = Unconfigured();
    }

    [Fact]
    public async Task EveryCall_ThrowsFileStorageNotConfigured_WithoutTheStorageSection()
    {
        using var storage = Unconfigured();

        Assert.Throws<FileStorageNotConfiguredException>(() => storage.CreateUploadUrl("uploads/a/b.png", "image/png"));
        await Assert.ThrowsAsync<FileStorageNotConfiguredException>(() => storage.GetInfoAsync("uploads/a/b.png"));
        await Assert.ThrowsAsync<FileStorageNotConfiguredException>(() => storage.DeleteAsync("uploads/a/b.png"));
    }
}
