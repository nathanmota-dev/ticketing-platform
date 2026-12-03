using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ticketing_platform.Common.Telemetry;
using ticketing_platform.Services.SeatChanges;
using TicketingPlatform.Tests.Common;

namespace TicketingPlatform.Tests.Services;

/// <summary>The <c>Features:RabbitMq</c> flag chooses how seat changes reach the other instances.</summary>
public class SeatChangesServiceCollectionExtensionsTests
{
    private static ServiceProvider BuildProvider(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<System.Diagnostics.Metrics.IMeterFactory, TestMeterFactory>();
        services.AddSingleton<TicketingMetrics>();

        services.AddSeatChanges(configuration);

        return services.BuildServiceProvider(validateScopes: true);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    public void AddSeatChanges_StaysInMemory_WithoutRabbitMq(string? flag)
    {
        using var provider = BuildProvider(new() { ["Features:RabbitMq"] = flag });

        Assert.IsType<InMemorySeatChangePublisher>(provider.GetRequiredService<ISeatChangePublisher>());
        Assert.NotNull(provider.GetRequiredService<SeatChangeHub>());
        Assert.Empty(provider.GetServices<IHostedService>());
    }

    [Fact]
    public void AddSeatChanges_PublishesToRabbitMq_AndRunsBothWorkers_WithRabbitMq()
    {
        using var provider = BuildProvider(new() { ["Features:RabbitMq"] = "true" });

        var publisher = Assert.IsType<RabbitMqSeatChangePublisher>(provider.GetRequiredService<ISeatChangePublisher>());
        Assert.Same(provider.GetRequiredService<RabbitMqSeatChangePublisher>(), publisher);

        var workers = provider.GetServices<IHostedService>().ToList();
        Assert.Equal(2, workers.Count);
        Assert.Contains(workers, w => w is SeatChangeForwarder);
        Assert.Same(provider.GetRequiredService<SeatChangeConsumer>(), Assert.Single(workers.OfType<SeatChangeConsumer>()));
    }

    [Fact]
    public void AddSeatChanges_AcceptsTheDefaults_WithoutARabbitMqSection()
    {
        using var provider = BuildProvider(new() { ["Features:RabbitMq"] = "true" });

        var settings = provider.GetRequiredService<IOptions<RabbitMqSettings>>().Value;

        Assert.Equal(5672, settings.CreateConnectionFactory("test").Port);
    }

    [Theory]
    [InlineData("RabbitMq:Host", "")]
    [InlineData("RabbitMq:Port", "0")]
    [InlineData("RabbitMq:SeatChangeTtl", "00:00:00")]
    [InlineData("RabbitMq:SeatChangeQueueLimit", "0")]
    public void AddSeatChanges_RejectsInvalidSettings_WithRabbitMq(string key, string value)
    {
        using var provider = BuildProvider(new() { ["Features:RabbitMq"] = "true", [key] = value });

        // ValidateOnStart runs this check when the API starts; here it runs when the options are read.
        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<RabbitMqSettings>>().Value);
    }

    [Theory]
    [InlineData(false, 5672)]
    [InlineData(true, 5671)]
    public void RabbitMqSettings_UseTheDefaultPortOfTheProtocol(bool useTls, int port)
    {
        var factory = new RabbitMqSettings { UseTls = useTls }.CreateConnectionFactory("test");

        Assert.Equal(port, factory.Port);
        Assert.Equal(useTls, factory.Ssl.Enabled);
        Assert.True(factory.AutomaticRecoveryEnabled);
        Assert.True(factory.TopologyRecoveryEnabled);
    }
}
