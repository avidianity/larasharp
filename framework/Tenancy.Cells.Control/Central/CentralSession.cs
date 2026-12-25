using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Exceptions;
using Npgsql;
using System.Data;
using System.Data.Common;

namespace Larasharp.Framework.Tenancy.Central;

/// <summary>
/// One connection to the central database that holds the lock of the control tool.
/// PostgreSQL releases the lock when this connection ends, and then nothing can write through it any more.
/// So a process that lost the lock cannot change what the next one does. Use it for one query at a time.
/// </summary>
internal sealed class CentralSession : IAsyncDisposable
{
    private readonly NpgsqlConnection connection;
    private NpgsqlTransaction? transaction;

    internal CentralSession(NpgsqlConnection connection, IDatabaseDriver driver)
    {
        this.connection = connection;
        Sql = ControlSql.On(driver, RunAsync);
    }

    /// <summary>Gets the SQL files on this connection, and in its transaction when one is open.</summary>
    internal EmbeddedSql Sql { get; }

    /// <summary>Gets a value indicating whether the connection ended, and the lock with it.</summary>
    internal bool IsLost => connection.State != ConnectionState.Open;

    internal bool HasTransaction => transaction is not null;

    /// <summary>Runs the queries of the work in one transaction. A failure undoes all of them.</summary>
    internal async Task<T> TransactionAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken)
    {
        if (HasTransaction)
            throw new InvalidOperationException("The session already has a transaction.");
        var current = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using var lifetime = current.ConfigureAwait(false);
        transaction = current;
        try
        {
            var result = await work().ConfigureAwait(false);
            await current.CommitAsync(cancellationToken).ConfigureAwait(false);
            return result;
        }
        finally
        {
            transaction = null;
        }
    }

    public ValueTask DisposeAsync() => connection.DisposeAsync();

    /// <summary>Opens the connection and tries to take the lock. The server notices a dead machine after about 30 seconds.</summary>
    internal async Task<bool> TryLockAsync(CancellationToken cancellationToken)
    {
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await RefusePoolerAsync(cancellationToken).ConfigureAwait(false);
        await Sql.ExecuteAsync("prepare_session", cancellationToken).ConfigureAwait(false);
        var taken = await Sql.ListAsync("try_lock", static reader => reader.GetBoolean(0), cancellationToken).ConfigureAwait(false);
        return taken.Single();
    }

    /// <summary>
    /// A pooler gives one server connection to several clients, so two processes could have the lock together.
    /// It must answer the start of a connection itself, and so it cannot tell the process that will run the queries.
    /// </summary>
    private async Task RefusePoolerAsync(CancellationToken cancellationToken)
    {
        var backend = await Sql.ListAsync("find_backend", static reader => reader.GetInt32(0), cancellationToken).ConfigureAwait(false);
        if (backend.Single() != connection.ProcessID)
        {
            throw new TenancyException(
                "The control tool reaches the central database through a connection pooler, and there its lock protects nothing. Set DB_HOST and DB_PORT to the PostgreSQL server itself.");
        }
    }

    private Task RunAsync(Func<DbConnection, DbTransaction?, Task> work, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return work(connection, transaction);
    }
}
