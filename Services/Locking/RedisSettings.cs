using StackExchange.Redis;

namespace ticketing_platform.Services.Locking;

/// <summary>Where the ticket lock lives. Without the <c>Redis</c> section it points at the docker-compose Redis.</summary>
public sealed class RedisSettings
{
    public const string SectionName = "Redis";

    public string Host { get; init; } = "localhost";
    public int Port { get; init; } = 6379;

    /// <summary>
    /// The API starts and keeps answering when Redis is down (the lock fails open to PostgreSQL). FailFast throws at
    /// once while disconnected instead of queueing the command until the timeout, and the short timeouts cap a Redis
    /// that hangs, so a dead Redis doesn't slow every reserve.
    /// </summary>
    public ConfigurationOptions ToConfigurationOptions()
    {
        var options = new ConfigurationOptions
        {
            AbortOnConnectFail = false,
            BacklogPolicy = BacklogPolicy.FailFast,
            ConnectTimeout = 500,
            SyncTimeout = 500,
            AsyncTimeout = 500
        };
        options.EndPoints.Add(Host, Port);
        return options;
    }
}
