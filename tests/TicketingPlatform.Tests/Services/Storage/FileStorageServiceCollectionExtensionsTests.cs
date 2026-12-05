using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ticketing_platform.Common;
using ticketing_platform.DTOs;
using ticketing_platform.Services.Security;
using ticketing_platform.Services.Storage;

namespace TicketingPlatform.Tests.Services.Storage;

/// <summary>The API starts without the <c>Storage</c> section (a local run or a load test); only the uploads fail.</summary>
public class FileStorageServiceCollectionExtensionsTests
{
    [Fact]
    public void AddFileStorage_ResolvesEverything_AndRefusesUploads_WithoutTheStorageSection()
    {
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton(TimeProvider.System);

        services.AddFileStorage();

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        using var scope = provider.CreateScope();

        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IFileAttacher>());
        Assert.Null(scope.ServiceProvider.GetRequiredService<IFileUrls>().GetPublicUrl("uploads/a/b.png"));

        var result = scope.ServiceProvider.GetRequiredService<IUploadService>().CreateUploadUrl(
            new CurrentUser(Guid.NewGuid(), IsAdmin: false), new CreateUploadRequest { ContentType = "image/png", Size = 1 });

        Assert.Equal(ErrorCode.FileStorageNotConfigured, result.Error);
    }
}
