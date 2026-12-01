using StackExchange.Redis;
using Testcontainers.Redis;

namespace TicketingPlatform.Tests.Integration;

/// <summary>
/// A throwaway Redis 8 (same image as docker-compose) for the ticket lock. Shared by the tests of a class; each test
/// locks its own new ticket ids, so they don't see each other's keys.
/// </summary>
public sealed class RedisFixture : IAsyncLifetime
{
    private readonly RedisContainer _container = new RedisBuilder("redis:8").Build();

    public IConnectionMultiplexer Connection { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        // Without Docker the tests are skipped (DockerFactAttribute), so there's nothing to start.
        if (!DockerFactAttribute.IsDockerAvailable)
        {
            return;
        }

        await _container.StartAsync();
        Connection = await ConnectionMultiplexer.ConnectAsync(_container.GetConnectionString());
    }

    public async Task DisposeAsync()
    {
        if (Connection is not null)
        {
            await Connection.DisposeAsync();
        }

        await _container.DisposeAsync();
    }
}
