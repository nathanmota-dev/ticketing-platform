using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;
using ticketing_platform.Data;
using ticketing_platform.Data.Security;

namespace TicketingPlatform.Tests.Integration;

/// <summary>
/// A throwaway PostgreSQL 18 (same image as docker-compose) with every migration applied. Shared by the tests of a
/// class; each test seeds its own event, so they don't see each other's rows.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:18").Build();

    /// <summary>
    /// A new context, like one request gets. Concurrent "users" each need their own. It connects as the owner, which
    /// skips row-level security; pass <paramref name="access"/> to run as the API does, under RLS.
    /// </summary>
    public AppDbContext CreateContext(DbAccessContext? access = null)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(_container.GetConnectionString())
            .UseSnakeCaseNamingConvention();

        if (access is not null)
        {
            options.AddInterceptors(new RowLevelSecurityInterceptor(access));
        }

        return new AppDbContext(options.Options);
    }

    public async Task InitializeAsync()
    {
        // Without Docker the tests are skipped (DockerFactAttribute), so there's nothing to start.
        if (!DockerFactAttribute.IsDockerAvailable)
        {
            return;
        }

        await _container.StartAsync();
        await using var context = CreateContext();
        await context.Database.MigrateAsync();
    }

    public async Task DisposeAsync() => await _container.DisposeAsync();
}

/// <summary>
/// A test that needs Docker (Testcontainers). Skipped, not failed, on machines without it, so the pre-commit hook
/// still runs everywhere. xUnit 2 has no dynamic skip, so it's decided when the attribute is built.
/// </summary>
public sealed class DockerFactAttribute : FactAttribute
{
    public static readonly bool IsDockerAvailable =
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DOCKER_HOST"))
        || File.Exists("/var/run/docker.sock")
        || OperatingSystem.IsWindows();

    public DockerFactAttribute()
    {
        if (!IsDockerAvailable)
        {
            Skip = "Docker isn't available.";
        }
    }
}

/// <summary>A <see cref="DockerFactAttribute"/> with data: skipped, not failed, on machines without Docker.</summary>
public sealed class DockerTheoryAttribute : TheoryAttribute
{
    public DockerTheoryAttribute()
    {
        if (!DockerFactAttribute.IsDockerAvailable)
        {
            Skip = "Docker isn't available.";
        }
    }
}
