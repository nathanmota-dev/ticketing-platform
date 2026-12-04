using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Testcontainers.RabbitMq;
using ticketing_platform.Services.SeatChanges;

namespace TicketingPlatform.Tests.Integration;

/// <summary>
/// A throwaway RabbitMQ 4 with the management plugin (same image as docker-compose), shared by the tests of a class.
/// Each test runs its own instances, with their own queues. The management HTTP API shows what the broker holds:
/// queues, their arguments, bindings and connections.
/// </summary>
public sealed class RabbitMqFixture : IAsyncLifetime
{
    private const string User = "ticketing";
    private const string Password = "ticketing";
    private const ushort AmqpPort = 5672;
    private const ushort ManagementPort = 15672;

    private readonly RabbitMqContainer _container = new RabbitMqBuilder("rabbitmq:4-management")
        .WithUsername(User)
        .WithPassword(Password)
        .WithPortBinding(ManagementPort, true)
        .Build();

    private HttpClient _management = null!;

    /// <summary>Settings that point to the container, with short delays so the tests don't wait.</summary>
    public RabbitMqSettings Settings(TimeSpan? seatChangeTtl = null, TimeSpan? holdExpiryGrace = null) => new()
    {
        Host = _container.Hostname,
        Port = _container.GetMappedPublicPort(AmqpPort),
        Username = User,
        Password = Password,
        SeatChangeTtl = seatChangeTtl ?? TimeSpan.FromSeconds(30),
        HoldExpiryGrace = holdExpiryGrace ?? TimeSpan.FromSeconds(5)
    };

    public async Task InitializeAsync()
    {
        // Without Docker the tests are skipped (DockerFactAttribute), so there's nothing to start.
        if (!DockerFactAttribute.IsDockerAvailable)
        {
            return;
        }

        await _container.StartAsync();

        _management = new HttpClient
        {
            BaseAddress = new Uri($"http://{_container.Hostname}:{_container.GetMappedPublicPort(ManagementPort)}/api/")
        };
        _management.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{User}:{Password}")));
    }

    public async Task DisposeAsync()
    {
        _management?.Dispose();
        await _container.DisposeAsync();
    }

    /// <summary>The queue as the management API shows it, or null when it doesn't exist.</summary>
    public async Task<JsonElement?> GetQueueAsync(string name)
    {
        var response = await _management.GetAsync($"queues/%2F/{Uri.EscapeDataString(name)}");
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// <summary>Waits until the queue is gone; the management API takes a moment to reflect a deletion.</summary>
    public async Task WaitUntilQueueIsGoneAsync(string name)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (await GetQueueAsync(name) is not null)
        {
            Assert.True(DateTime.UtcNow < deadline, $"Queue {name} is still there.");
            await Task.Delay(250);
        }
    }

    /// <summary>The exchanges that route to the queue (besides the default one).</summary>
    public async Task<IReadOnlyList<string>> GetQueueSourcesAsync(string name)
    {
        var bindings = await _management.GetFromJsonAsync<JsonElement>($"queues/%2F/{Uri.EscapeDataString(name)}/bindings");
        return bindings.EnumerateArray()
            .Select(b => b.GetProperty("source").GetString()!)
            .Where(source => source.Length > 0)
            .ToList();
    }

    /// <summary>
    /// Closes the connection with this client name from the broker's side, as a broker restart or a network drop
    /// would. Waits until the management API lists it, since it refreshes its stats every few seconds.
    /// </summary>
    public async Task CloseConnectionAsync(string clientName)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var connections = await _management.GetFromJsonAsync<JsonElement>("connections");
            var name = connections.EnumerateArray()
                .Where(c => c.TryGetProperty("client_properties", out var props) &&
                            props.TryGetProperty("connection_name", out var connectionName) &&
                            connectionName.GetString() == clientName)
                .Select(c => c.GetProperty("name").GetString())
                .FirstOrDefault();

            if (name is not null)
            {
                var response = await _management.DeleteAsync($"connections/{Uri.EscapeDataString(name)}");
                response.EnsureSuccessStatusCode();
                return;
            }

            Assert.True(DateTime.UtcNow < deadline, $"Connection {clientName} never showed up in the management API.");
            await Task.Delay(500);
        }
    }
}
