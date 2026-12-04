using Npgsql;

namespace ticketing_platform.Data;

public class DatabaseSettings
{
    public const string SectionName = "Database";

    /// <summary>Npgsql's own default for <see cref="MaxPoolSize"/>.</summary>
    public const int DefaultMaxPoolSize = 100;

    public string Host { get; init; } = string.Empty;
    public int Port { get; init; } = 5432;
    public string Name { get; init; } = string.Empty;
    public string Username { get; init; } = string.Empty;
    public string Password { get; init; } = string.Empty;

    /// <summary>
    /// Most connections this instance opens to PostgreSQL. With N instances, N × this has to fit in PostgreSQL's
    /// <c>max_connections</c>, or the extra connections are refused ("too many clients") and the requests fail with
    /// 500. Within the limit, a request waits for a free connection of the pool instead. See Docs/teste-de-carga.md.
    /// </summary>
    public int MaxPoolSize { get; init; } = DefaultMaxPoolSize;

    public string ToConnectionString() => new NpgsqlConnectionStringBuilder
    {
        Host = Host,
        Port = Port,
        Database = Name,
        Username = Username,
        Password = Password,
        MaxPoolSize = MaxPoolSize
    }.ConnectionString;
}
