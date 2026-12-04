using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ticketing_platform.Common.Telemetry;
using ticketing_platform.Services.HoldExpiry;
using ticketing_platform.Services.SeatChanges;
using TicketingPlatform.Tests.Common;

namespace TicketingPlatform.Tests.Services.HoldExpiry;

/// <summary>The <c>Features:RabbitMq</c> flag chooses whether the holds also expire proactively, through RabbitMQ.</summary>
public class HoldExpiryServiceCollectionExtensionsTests
{
    private static ServiceProvider BuildProvider(Dictionary<string, string?> settings, bool withSeatChanges = false)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<System.Diagnostics.Metrics.IMeterFactory, TestMeterFactory>();
        services.AddSingleton<TicketingMetrics>();

        if (withSeatChanges)
        {
            services.AddSeatChanges(configuration);
        }

        services.AddHoldExpiry(configuration);

        return services.BuildServiceProvider(validateScopes: true);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    public void AddHoldExpiry_SchedulesNothing_WithoutRabbitMq(string? flag)
    {
        using var provider = BuildProvider(new() { ["Features:RabbitMq"] = flag });

        Assert.IsType<NoOpHoldExpiryScheduler>(provider.GetRequiredService<IHoldExpiryScheduler>());
        Assert.Empty(provider.GetServices<IHostedService>());
        using var scope = provider.CreateScope();
        Assert.Null(scope.ServiceProvider.GetService<IHoldExpiryHandler>());
    }

    [Fact]
    public void AddHoldExpiry_SchedulesInRabbitMq_AndRunsBothWorkers_WithRabbitMq()
    {
        using var provider = BuildProvider(new() { ["Features:RabbitMq"] = "true" });

        var scheduler = Assert.IsType<RabbitMqHoldExpiryScheduler>(provider.GetRequiredService<IHoldExpiryScheduler>());
        Assert.Same(provider.GetRequiredService<RabbitMqHoldExpiryScheduler>(), scheduler);

        var workers = provider.GetServices<IHostedService>().ToList();
        Assert.Equal(2, workers.Count);
        Assert.Contains(workers, w => w is HoldExpiryForwarder);
        Assert.Same(provider.GetRequiredService<HoldExpiryConsumer>(), Assert.Single(workers.OfType<HoldExpiryConsumer>()));
    }

    [Fact]
    public void AddHoldExpiry_RegistersTheHandlerPerScope_WithRabbitMq()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Features:RabbitMq"] = "true" })
            .Build();

        // One scope per message: the handler takes the scoped DbContext and DbAccessContext.
        var descriptor = new ServiceCollection().AddHoldExpiry(configuration)
            .Single(d => d.ServiceType == typeof(IHoldExpiryHandler));

        Assert.Equal(ServiceLifetime.Scoped, descriptor.Lifetime);
        Assert.Equal(typeof(HoldExpiryHandler), descriptor.ImplementationType);
    }

    [Fact]
    public void AddHoldExpiry_SharesTheRabbitMqSettings_WithTheSeatChanges()
    {
        using var provider = BuildProvider(
            new() { ["Features:RabbitMq"] = "true", ["RabbitMq:HoldExpiryGrace"] = "00:00:10" }, withSeatChanges: true);

        Assert.Single(provider.GetServices<IValidateOptions<RabbitMqSettings>>());
        Assert.Equal(TimeSpan.FromSeconds(10), provider.GetRequiredService<IOptions<RabbitMqSettings>>().Value.HoldExpiryGrace);
        Assert.Equal(4, provider.GetServices<IHostedService>().Count());
    }

    [Fact]
    public void AddHoldExpiry_RejectsANegativeGrace_WithRabbitMq()
    {
        using var provider = BuildProvider(new() { ["Features:RabbitMq"] = "true", ["RabbitMq:HoldExpiryGrace"] = "-00:00:01" });

        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<RabbitMqSettings>>().Value);
    }

    [Theory]
    [InlineData(10, 5, 605, "hold-expiry.wait.605s")]
    [InlineData(2, 0, 120, "hold-expiry.wait.120s")]
    [InlineData(10, 0.2, 601, "hold-expiry.wait.601s")]
    public void Topology_WaitsTheHoldPlusTheGrace_InWholeSeconds(int holdMinutes, double graceSeconds, int seconds, string queue)
    {
        var delay = HoldExpiryTopology.Delay(
            new ticketing_platform.Services.BookingSettings { HoldMinutes = holdMinutes },
            new RabbitMqSettings { HoldExpiryGrace = TimeSpan.FromSeconds(graceSeconds) });

        Assert.Equal(TimeSpan.FromSeconds(seconds), delay);
        Assert.Equal(queue, HoldExpiryTopology.WaitQueueName(delay));
    }
}
