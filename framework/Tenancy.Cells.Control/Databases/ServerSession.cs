using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;
using Npgsql;
using System.Data;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>
/// One connection of a step, without a pool, because an idle session of a pool would keep a database in use.
/// Its name contains the move, so the next process can find and end it.
/// </summary>
internal sealed class ServerSession : IAsyncDisposable
{
    internal const string Maintenance = "postgres";
    private static readonly PostgresDatabaseDriver Driver = new();
    private readonly NpgsqlDataSource address;
    private readonly NpgsqlConnection connection;
    private NpgsqlTransaction? transaction;

    private ServerSession(NpgsqlDataSource address)
    {
        this.address = address;
        connection = address.CreateConnection();
        Sql = ControlSql.On(Driver, (work, _) => RunAsync(() => work(this.connection, transaction)));
    }

    internal EmbeddedSql Sql { get; }

    internal ServerIdentity Server { get; private set; } = null!;

    internal static string NameOf(Guid move) => $"larasharp-move-{move:N}";

    internal static async Task<ServerSession> OpenAsync(DatabaseConnectionOptions options, Guid move, CancellationToken cancellationToken)
    {
        var settings = new NpgsqlConnectionStringBuilder(PostgresDatabaseDriver.BuildConnectionString(options, readOnly: false))
        {
            Pooling = false,
            KeepAlive = 15,
            CommandTimeout = 0,
            ApplicationName = NameOf(move),
            // The database or the login can have another path, and the driver already uses it for its first query.
            SearchPath = "pg_catalog",
        };
        var address = new NpgsqlDataSourceBuilder(settings.ConnectionString);
        // The tool reads no type of a tenant, and the driver fails when the name of one is too long for it.
        address.ConfigureTypeLoading(static types => types.EnableTypeLoading(false));
        var session = new ServerSession(address.Build());
        try
        {
            await session.connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await DirectConnection.RequireAsync(
                session.connection,
                session.Sql,
                $"The control tool reaches the server '{options.Host}:{options.Port}' through a connection pooler. Use the address of the PostgreSQL server itself.",
                cancellationToken).ConfigureAwait(false);
            await session.Sql.ExecuteAsync("copy_session", cancellationToken).ConfigureAwait(false);
            session.Server = (await session.Sql.ListAsync("copy_server", ServerIdentity.Read, cancellationToken).ConfigureAwait(false)).Single();
            return session;
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    internal static string Quote(string name) => Driver.QuoteIdentifier(name);

    internal static string Literal(string text) => $"E'{text.Replace("\\", @"\\", StringComparison.Ordinal).Replace("'", "''", StringComparison.Ordinal)}'";

    /// <summary>Runs one statement whose names cannot be parameters.</summary>
    internal async Task ExecuteAsync(string statement, CancellationToken cancellationToken)
    {
        var command = CreateCommand(statement);
        await using var lifetime = command.ConfigureAwait(false);
        await RunAsync(() => command.ExecuteNonQueryAsync(cancellationToken)).ConfigureAwait(false);
    }

    /// <summary>Reads the text columns of the single row that a statement of the catalog gives.</summary>
    internal async Task<string> ReadAsync(string statement, CancellationToken cancellationToken)
    {
        var command = CreateCommand(statement);
        await using var lifetime = command.ConfigureAwait(false);
        NpgsqlDataReader? reader = null;
        await RunAsync(async () => reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
        await using var readerLifetime = reader!.ConfigureAwait(false);
        await reader!.ReadAsync(cancellationToken).ConfigureAwait(false);
        return string.Join('/', Enumerable.Range(0, reader.FieldCount).Select(column => reader.IsDBNull(column) ? "" : reader.GetString(column)));
    }

    internal Task<List<string>> ListAsync(string name, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters) =>
        Sql.ListAsync(name, static reader => reader.GetString(0), cancellationToken, parameters);

    /// <summary>Runs changes that belong together. Only one process at a time is inside such a transaction on a server.</summary>
    internal async Task ChangeAsync(Func<Task> work, CancellationToken cancellationToken)
    {
        await TransactionAsync(async () =>
        {
            await Sql.ExecuteAsync("copy_lock", cancellationToken).ConfigureAwait(false);
            await work().ConfigureAwait(false);
        }, IsolationLevel.ReadCommitted, cancellationToken).ConfigureAwait(false);
    }

    internal Task TransactionAsync(Func<Task> work, IsolationLevel isolation, CancellationToken cancellationToken) =>
        TransactionAsync(work, isolation, keep: true, cancellationToken);

    /// <summary>Runs work that must leave nothing behind.</summary>
    internal Task TryOutAsync(Func<Task> work, CancellationToken cancellationToken) =>
        TransactionAsync(work, IsolationLevel.ReadCommitted, keep: false, cancellationToken);

    private async Task TransactionAsync(Func<Task> work, IsolationLevel isolation, bool keep, CancellationToken cancellationToken)
    {
        NpgsqlTransaction? current = null;
        await RunAsync(async () => current = await connection.BeginTransactionAsync(isolation, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
        await using var lifetime = current!.ConfigureAwait(false);
        transaction = current;
        try
        {
            await work().ConfigureAwait(false);
            await RunAsync(() => keep ? current!.CommitAsync(cancellationToken) : current!.RollbackAsync(cancellationToken)).ConfigureAwait(false);
        }
        finally
        {
            transaction = null;
        }
    }

    /// <summary>
    /// Text of a tenant database can be part of the statement, and it must never become a second statement.
    /// Without a parameter, the driver divides a text at its semicolons and sends each part.
    /// With one that has no name, it sends the text as it is, and PostgreSQL refuses more than one statement.
    /// </summary>
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Every name is quoted, and the rest comes from this folder or from the catalog.")]
    private NpgsqlCommand CreateCommand(string statement) =>
        new(statement, connection, transaction) { Parameters = { new NpgsqlParameter { Value = 0 } } };

    /// <summary>The driver reports a connection that ended between two queries as a wrong use of it, which nobody could explain.</summary>
    private async Task RunAsync(Func<Task> work)
    {
        try
        {
            await work().ConfigureAwait(false);
        }
        catch (InvalidOperationException error) when (connection.State != ConnectionState.Open)
        {
            throw new TenancyException($"The control tool lost its connection to the server '{connection.Host}:{connection.Port}'. Try again.", error);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await connection.DisposeAsync().ConfigureAwait(false);
        await address.DisposeAsync().ConfigureAwait(false);
    }
}
