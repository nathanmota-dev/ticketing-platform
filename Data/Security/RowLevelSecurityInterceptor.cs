using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace ticketing_platform.Data.Security;

/// <summary>
/// Makes every connection of the request run as <see cref="AppRole"/> with the caller from <see cref="DbAccessContext"/>,
/// so the row-level security policies apply. The database user of the connection string owns the tables (and is a
/// superuser in docker-compose), and both skip RLS; the role the API switches to doesn't.
/// <para>
/// It runs on every open, and EF opens a connection per command outside a transaction, so each open reads the current
/// caller. All four settings are written every time, so nothing from a previous request survives in a pooled connection.
/// They're session settings: with PgBouncer in transaction pooling they'd need <c>set_config(..., true)</c> per transaction.
/// </para>
/// </summary>
public sealed class RowLevelSecurityInterceptor(DbAccessContext access) : DbConnectionInterceptor
{
    /// <summary>The role created by the <c>EnableRowLevelSecurity</c> migration.</summary>
    public const string AppRole = "ticketing_app";

    private const string SetContextSql =
        "SELECT set_config('role', @role, false), set_config('app.user_id', @user_id, false), " +
        "set_config('app.is_admin', @is_admin, false), set_config('app.system', @system, false)";

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        using var command = CreateCommand(connection);
        command.ExecuteNonQuery();
    }

    public override async Task ConnectionOpenedAsync(
        DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        await using var command = CreateCommand(connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private DbCommand CreateCommand(DbConnection connection)
    {
        var command = connection.CreateCommand();
        command.CommandText = SetContextSql;
        AddParameter(command, "role", AppRole);
        AddParameter(command, "user_id", access.UserId?.ToString() ?? string.Empty);
        AddParameter(command, "is_admin", access.IsAdmin ? "on" : "off");
        AddParameter(command, "system", access.IsSystem ? "on" : "off");
        return command;
    }

    private static void AddParameter(DbCommand command, string name, string value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
