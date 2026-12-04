using Npgsql;
using ticketing_platform.Data;

namespace TicketingPlatform.Tests.Data;

public class DatabaseSettingsTests
{
    private static DatabaseSettings Settings(int? maxPoolSize = null) => maxPoolSize is { } size
        ? new DatabaseSettings { Host = "db", Name = "ticketing", Username = "app", Password = "secret", MaxPoolSize = size }
        : new DatabaseSettings { Host = "db", Name = "ticketing", Username = "app", Password = "secret" };

    // ---- ToConnectionString ----

    [Fact]
    public void ToConnectionString_KeepsNpgsqlDefaultPoolSize_WhenNotSet()
    {
        var builder = new NpgsqlConnectionStringBuilder(Settings().ToConnectionString());

        Assert.Equal(DatabaseSettings.DefaultMaxPoolSize, builder.MaxPoolSize);
        Assert.Equal(new NpgsqlConnectionStringBuilder().MaxPoolSize, builder.MaxPoolSize);
    }

    [Fact]
    public void ToConnectionString_UsesMaxPoolSize_WhenSet()
    {
        var builder = new NpgsqlConnectionStringBuilder(Settings(maxPoolSize: 30).ToConnectionString());

        Assert.Equal(30, builder.MaxPoolSize);
        Assert.Equal("db", builder.Host);
        Assert.Equal("ticketing", builder.Database);
        Assert.Equal("app", builder.Username);
    }
}
