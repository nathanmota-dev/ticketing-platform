using Moq;
using StackExchange.Redis;

namespace TicketingPlatform.Tests.Common;

/// <summary>
/// A Redis that is reachable but too slow: every command fails with <see cref="RedisTimeoutException"/>, as under load
/// when an answer takes longer than the 500 ms the API waits. Unlike a dead Redis (<see cref="RedisConnectionException"/>),
/// the timeout isn't a <see cref="RedisException"/>, so fail-open code has to catch it on its own.
/// </summary>
public static class TimingOutRedis
{
    public static IConnectionMultiplexer Create()
    {
        var timeout = new RedisTimeoutException("Timeout awaiting response (timeout is 500ms)", CommandStatus.Sent);
        var db = new Mock<IDatabase>();
        db.SetReturnsDefault(Task.FromException<RedisValue>(timeout));
        db.SetReturnsDefault(Task.FromException<bool>(timeout));
        db.SetReturnsDefault(Task.FromException<long>(timeout));
        db.SetReturnsDefault(Task.FromException<RedisResult>(timeout));

        var connection = new Mock<IConnectionMultiplexer>();
        connection.Setup(c => c.GetDatabase(It.IsAny<int>(), It.IsAny<object?>())).Returns(db.Object);
        return connection.Object;
    }
}
