using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using StackExchange.Redis;
using ticketing_platform.Common.Telemetry;
using ticketing_platform.Repositories;
using ticketing_platform.Services;
using ticketing_platform.Services.Caching;
using ticketing_platform.Services.Storage;
using TicketingPlatform.Tests.Common;

namespace TicketingPlatform.Tests.Services;

/// <summary>The <c>Features:Cache</c> flag chooses which <see cref="IEventService"/> the API uses.</summary>
public class EventCacheServiceCollectionExtensionsTests
{
    private static ServiceProvider BuildProvider(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        var services = new ServiceCollection();
        // The host registers it in the API; BindConfiguration reads it.
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton(Mock.Of<IEventRepository>());
        services.AddSingleton(Mock.Of<IVenueRepository>());
        services.AddSingleton(Mock.Of<ITicketRepository>());
        services.AddSingleton(Mock.Of<IFileAttacher>());
        services.AddSingleton(Mock.Of<IFileUrls>());
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(Mock.Of<IConnectionMultiplexer>());
        services.AddSingleton<System.Diagnostics.Metrics.IMeterFactory, TestMeterFactory>();
        services.AddSingleton<TicketingMetrics>();

        services.AddEventService(configuration);

        return services.BuildServiceProvider(validateScopes: true);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    public void AddEventService_ReadsTheDatabase_WhenTheCacheIsOff(string? flag)
    {
        using var provider = BuildProvider(new() { ["Features:Cache"] = flag });
        using var scope = provider.CreateScope();

        Assert.IsType<EventService>(scope.ServiceProvider.GetRequiredService<IEventService>());
    }

    [Fact]
    public void AddEventService_WrapsTheServiceWithTheCache_WhenTheCacheIsOn()
    {
        using var provider = BuildProvider(new() { ["Features:Cache"] = "true" });
        using var scope = provider.CreateScope();

        Assert.IsType<CachedEventService>(scope.ServiceProvider.GetRequiredService<IEventService>());
    }

    [Fact]
    public void AddEventService_RejectsANonPositiveTtl_WhenTheCacheIsOn()
    {
        using var provider = BuildProvider(new() { ["Features:Cache"] = "true", ["EventCache:ListTtl"] = "00:00:00" });

        // ValidateOnStart runs this check when the API starts; here it runs when the options are read.
        Assert.Throws<OptionsValidationException>(
            () => provider.GetRequiredService<IOptions<EventCacheSettings>>().Value);
    }
}
