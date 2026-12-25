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
    internal const string LostMessage = "The control tool lost its connection to the central database.";
    private static readonly TimeSpan WatchInterval = TimeSpan.FromMilliseconds(250);
    private readonly NpgsqlConnection connection;
    private readonly CancellationTokenSource lost = new();
    private readonly CancellationTokenSource closed = new();
    private Task watch = Task.CompletedTask;
    private NpgsqlTransaction? transaction;

    internal CentralSession(NpgsqlConnection connection, IDatabaseDriver driver)
    {
        this.connection = connection;
        Sql = ControlSql.On(driver, RunAsync);
    }

    /// <summary>
    /// Gets the SQL files on this connection, and in its transaction when one is open. Each statement has 10 seconds.
    /// Use <see cref="EmbeddedSql.WithLimit"/> for one that needs longer. While it runs, <see cref="Lost"/> can come as late as its limit
    /// when the network is silent, so do nothing else at the same time.
    /// </summary>
    internal EmbeddedSql Sql { get; }

    /// <summary>Gets a value indicating whether the connection ended, and the lock with it.</summary>
    internal bool IsLost => connection.State != ConnectionState.Open;

    /// <summary>
    /// Gets a token that is cancelled when the connection ended. A closed connection is noticed in about 2 seconds,
    /// and a network without any answer in about 12 seconds. The server gives the lock of a silent client away after about 30 seconds,
    /// but at once when it ends the session itself. So another process can have the lock before this token comes.
    /// A statement with a longer limit delays the token by up to that limit, and then this is possible for a silent network too.
    /// </summary>
    internal CancellationToken Lost => lost.Token;

    /// <summary>Gets how often something used the connection, with or without success.</summary>
    internal long Uses { get; private set; }

    internal bool HasTransaction => transaction is not null;

    /// <summary>Runs the queries of the work in one transaction. A failure undoes all of them.</summary>
    internal async Task<T> TransactionAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken)
    {
        if (HasTransaction)
            throw new InvalidOperationException("The session already has a transaction.");
        NpgsqlTransaction? current = null;
        await RunAsync(async (_, _) => current = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        await using var lifetime = current!.ConfigureAwait(false);
        transaction = current;
        try
        {
            var result = await work().ConfigureAwait(false);
            await RunAsync((_, _) => current!.CommitAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
            return result;
        }
        finally
        {
            transaction = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await closed.CancelAsync().ConfigureAwait(false);
        await watch.ConfigureAwait(false);
        await connection.DisposeAsync().ConfigureAwait(false);
        closed.Dispose();
        lost.Dispose();
    }

    /// <summary>Opens the connection and tries to take the lock. The server notices a dead machine after about 30 seconds.</summary>
    internal async Task<bool> TryLockAsync(CancellationToken cancellationToken)
    {
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await RefusePoolerAsync(cancellationToken).ConfigureAwait(false);
        await Sql.ExecuteAsync("prepare_session", cancellationToken).ConfigureAwait(false);
        var taken = await Sql.ListAsync("try_lock", static reader => reader.GetBoolean(0), cancellationToken).ConfigureAwait(false);
        watch = WatchAsync();
        return taken.Single();
    }

    /// <summary>Npgsql asks the server every 2 seconds while the connection is idle, and closes the connection when no answer comes.</summary>
    private async Task WatchAsync()
    {
        while (!closed.IsCancellationRequested)
        {
            if (IsLost)
            {
                await lost.CancelAsync().ConfigureAwait(false);
                return;
            }

            await Task.Delay(WatchInterval, closed.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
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

    /// <summary>The driver reports a connection that ended between two queries as a wrong use of it, which nobody could explain.</summary>
    private async Task RunAsync(Func<DbConnection, DbTransaction?, Task> work, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Uses++;
        try
        {
            await work(connection, transaction).ConfigureAwait(false);
        }
        catch (InvalidOperationException error) when (IsLost)
        {
            throw new TenancyException(LostMessage, error);
        }
    }
}
