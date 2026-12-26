using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Tenancy.Exceptions;
using Npgsql;
using System.Net.Sockets;

namespace Larasharp.Framework.Tenancy.Central;

/// <summary>The central database, as the control tool uses it.</summary>
internal sealed class ControlDatabase(IDatabaseManager manager, ControlSettings settings)
{
    /// <summary>Gets SQL for reading, and for rows that need no lock. An action must write through its <see cref="CentralSession"/>.</summary>
    internal EmbeddedSql Sql => ControlSql.On(manager.CentralConnection().OnWrite());

    /// <summary>Takes the lock that only one control process has, or returns null while another process has it.</summary>
    internal async Task<CentralSession?> TryLockAsync(CancellationToken cancellationToken)
    {
        var address = new NpgsqlConnectionStringBuilder(PostgresDatabaseDriver.BuildConnectionString(settings.Central, readOnly: false))
        {
            // A pool keeps the connection, and with it the lock.
            Pooling = false,

            // Both limits together are shorter than the 30 seconds after which the server gives the lock of a silent client away.
            KeepAlive = 2,
            CommandTimeout = 10,
        };
        var session = new CentralSession(new NpgsqlConnection(address.ConnectionString), manager.CentralConnection().Driver);
        try
        {
            if (await session.TryLockAsync(cancellationToken).ConfigureAwait(false))
                return session;
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        await session.DisposeAsync().ConfigureAwait(false);
        return null;
    }

    /// <summary>Explains a failure without connection details, or returns null when no safe explanation exists.</summary>
    internal string? Explain(Exception error) => error switch
    {
        TenancyException => error.Message,
        PostgresException { SqlState: PostgresErrorCodes.LockNotAvailable } =>
            "The control tool waited for a lock in PostgreSQL that another session holds. End the transaction of that session, and try again.",
        PostgresException { SqlState: PostgresErrorCodes.InvalidCatalogName } missing =>
            $"PostgreSQL refused with {missing.SqlState}: {CellText.Clean(missing.MessageText)}. Somebody deleted this database, or a setting has a wrong name.",
        _ when MigrationFailure.Describe(error, manager.CentralConnection().Driver.DescribeFailure(error)) is { } reason => CellText.Clean(reason, limit: 1000),
        // The states 57P* say that the server stops or starts, so the settings are right.
        PostgresException refusal when !refusal.SqlState.StartsWith("57P", StringComparison.Ordinal) => $"PostgreSQL refused with {refusal.SqlState}. Check the settings DB_* and CONTROL_SERVER_* and the rights of their logins.",
        // On some systems the driver reports a connection that the server closed while it opened as a plain socket error.
        NpgsqlException or SocketException => "A PostgreSQL server does not answer. Check the settings DB_* and CONTROL_SERVER_*, and try again.",
        _ => null,
    };
}
