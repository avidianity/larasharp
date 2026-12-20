using Npgsql;

namespace Larasharp.Framework.Database;

/// <summary>
/// An ambient PostgreSQL transaction that queue writes join and that defers after-commit dispatches.
/// The database driver stores jobs inside it, so a rollback discards them; other drivers wait for the commit.
/// </summary>
public sealed class DatabaseTransaction
{
    private static readonly AsyncLocal<DatabaseTransaction?> Active = new();
    private readonly List<Func<CancellationToken, Task>> committed = [];
    private readonly List<Func<CancellationToken, Task>> rolledBack = [];

    private DatabaseTransaction(NpgsqlDataSource dataSource, NpgsqlConnection connection, NpgsqlTransaction transaction)
    {
        DataSource = dataSource;
        Connection = connection;
        Transaction = transaction;
    }

    /// <summary>Gets the transaction active in the current asynchronous flow, if any.</summary>
    public static DatabaseTransaction? Current => Active.Value;

    /// <summary>Gets the data source the transaction belongs to.</summary>
    public NpgsqlDataSource DataSource { get; }

    /// <summary>Gets the open connection.</summary>
    public NpgsqlConnection Connection { get; }

    /// <summary>Gets the underlying transaction.</summary>
    public NpgsqlTransaction Transaction { get; }

    /// <summary>
    /// Runs work in a transaction, commits it, then runs after-commit callbacks.
    /// An exception during work rolls back and runs rollback callbacks. Nested calls on the same source use savepoints.
    /// Callback errors propagate after all callbacks have run. A committed transaction stays committed.
    /// </summary>
    /// <param name="dataSource">The database.</param>
    /// <param name="work">The work to run.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes after the commit and its callbacks.</returns>
    public static async Task RunAsync(NpgsqlDataSource dataSource, Func<DatabaseTransaction, Task> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentNullException.ThrowIfNull(work);
        if (Current is { } outer && ReferenceEquals(outer.DataSource, dataSource))
        {
            await outer.NestedAsync(work, cancellationToken).ConfigureAwait(false);
            return;
        }
        var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
                await new DatabaseTransaction(dataSource, connection, transaction).CompleteAsync(work, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Registers a callback that runs after a successful commit.</summary>
    /// <param name="callback">The callback.</param>
    public void AfterCommit(Func<CancellationToken, Task> callback) => committed.Add(callback);

    /// <summary>Registers a callback that runs after a rollback.</summary>
    /// <param name="callback">The callback.</param>
    public void AfterRollback(Func<CancellationToken, Task> callback) => rolledBack.Add(callback);

    private async Task NestedAsync(Func<DatabaseTransaction, Task> work, CancellationToken cancellationToken)
    {
        var name = $"nested_{Guid.NewGuid():N}";
        var commitStart = committed.Count;
        var rollbackStart = rolledBack.Count;
        await Transaction.SaveAsync(name, cancellationToken).ConfigureAwait(false);
        try
        {
            await work(this).ConfigureAwait(false);
            await Transaction.ReleaseAsync(name, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await Transaction.RollbackAsync(name, CancellationToken.None).ConfigureAwait(false);
            await Transaction.ReleaseAsync(name, CancellationToken.None).ConfigureAwait(false);
            var callbacks = rolledBack[rollbackStart..];
            committed.RemoveRange(commitStart, committed.Count - commitStart);
            rolledBack.RemoveRange(rollbackStart, callbacks.Count);
            await RunAllAsync(callbacks, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private async Task CompleteAsync(Func<DatabaseTransaction, Task> work, CancellationToken cancellationToken)
    {
        var previous = Active.Value;
        Active.Value = this;
        try
        {
            await work(this).ConfigureAwait(false);
            await Transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            Active.Value = previous;
            await Transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            await Connection.CloseAsync().ConfigureAwait(false);
            await RunAllAsync(rolledBack, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        finally
        {
            Active.Value = previous;
        }
        await Connection.CloseAsync().ConfigureAwait(false);
        await RunAllAsync(committed, cancellationToken).ConfigureAwait(false);
    }

    private static async Task RunAllAsync(List<Func<CancellationToken, Task>> callbacks, CancellationToken cancellationToken)
    {
        List<Exception> errors = [];
        foreach (var callback in callbacks)
        {
            try
            {
                await callback(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                errors.Add(exception);
            }
        }
        if (errors.Count == 1)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(errors[0]);
        if (errors.Count > 1)
            throw new AggregateException(errors);
    }
}
