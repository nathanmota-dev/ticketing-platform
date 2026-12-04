using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using StackExchange.Redis;
using ticketing_platform.Common.Telemetry;
using ticketing_platform.Services;
using ticketing_platform.Services.WaitingQueue;
using TicketingPlatform.Tests.Common;

namespace TicketingPlatform.Tests.Services.WaitingQueue;

/// <summary>The <c>Features:WaitingQueue</c> flag chooses the queue, and the settings are checked only when it's on.</summary>
public class WaitingQueueServiceCollectionExtensionsTests
{
    private static ServiceProvider BuildProvider(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(Mock.Of<IConnectionMultiplexer>());
        services.AddSingleton<System.Diagnostics.Metrics.IMeterFactory, TestMeterFactory>();
        services.AddSingleton<TicketingMetrics>();
        services.AddOptions<BookingSettings>().BindConfiguration(BookingSettings.SectionName);

        services.AddWaitingQueue(configuration);

        return services.BuildServiceProvider(validateScopes: true);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    public void AddWaitingQueue_AdmitsEveryone_WhenTheQueueIsOff(string? flag)
    {
        // Settings that would be invalid aren't checked while the queue is off.
        using var provider = BuildProvider(new() { ["Features:WaitingQueue"] = flag, ["WaitingQueue:PassMinutes"] = "1" });

        Assert.IsType<DisabledWaitingQueue>(provider.GetRequiredService<IWaitingQueue>());
        using var scope = provider.CreateScope();
        Assert.IsType<WaitingQueueService>(scope.ServiceProvider.GetRequiredService<IWaitingQueueService>());
    }

    [Fact]
    public void AddWaitingQueue_UsesRedis_WhenTheQueueIsOn()
    {
        using var provider = BuildProvider(new() { ["Features:WaitingQueue"] = "true" });

        var queue = Assert.IsType<RedisWaitingQueue>(provider.GetRequiredService<IWaitingQueue>());
        Assert.Equal((RedisKey)"waiting-queue:active", queue.ActiveKey);
    }

    [Theory]
    [InlineData("WaitingQueue:PassMinutes", "5")] // shorter than the 10 minute hold
    [InlineData("WaitingQueue:MaxActiveBuyers", "0")]
    [InlineData("WaitingQueue:IdleSeconds", "6")] // less than two polls of 5 s
    public void AddWaitingQueue_RefusesInvalidSettings_WhenTheQueueIsOn(string key, string value)
    {
        using var provider = BuildProvider(new() { ["Features:WaitingQueue"] = "true", [key] = value });

        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<WaitingQueueSettings>>().Value);
    }
}
