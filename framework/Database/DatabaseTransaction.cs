using System.Runtime.ExceptionServices;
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
    private readonly List<(int Level, Func<CancellationToken, Task> Callback)> rolledBack = [];
    private readonly Hooks hooks;
    private int depth;
    private bool completed;

    private DatabaseTransaction(NpgsqlDataSource dataSource, NpgsqlConnection connection, NpgsqlTransaction transaction, Hooks hooks)
    {
        DataSource = dataSource;
        Connection = connection;
        Transaction = transaction;
        this.hooks = hooks;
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
                await new DatabaseTransaction(dataSource, connection, transaction, Hooks.For(connection, transaction))
                    .CompleteAsync(work, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Registers a callback that runs after a successful commit.</summary>
    /// <param name="callback">The callback.</param>
    public void AfterCommit(Func<CancellationToken, Task> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        EnsureActive();
        committed.Add(callback);
    }

    /// <summary>Registers a callback that runs after a rollback.</summary>
    /// <param name="callback">The callback.</param>
    public void AfterRollback(Func<CancellationToken, Task> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        EnsureActive();
        rolledBack.Add((depth, callback));
    }

    internal static Task RunForTestAsync(Hooks hooks, Func<DatabaseTransaction, Task> work, CancellationToken cancellationToken) =>
        new DatabaseTransaction(null!, null!, null!, hooks).CompleteAsync(work, cancellationToken);

    internal async Task NestedAsync(Func<DatabaseTransaction, Task> work, CancellationToken cancellationToken)
    {
        var name = $"nested_{Guid.NewGuid():N}";
        var commitStart = committed.Count;
        var rollbackStart = rolledBack.Count;
        await hooks.SaveAsync(name, cancellationToken).ConfigureAwait(false);
        depth++;
        Exception? failure = null;
        try
        {
            await work(this).ConfigureAwait(false);
            await hooks.ReleaseAsync(name, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            failure = exception;
        }
        finally
        {
            depth--;
        }

        if (failure is null)
            return;

        await SuppressAsync(() => hooks.RollbackSavepointAsync(name, CancellationToken.None)).ConfigureAwait(false);
        await SuppressAsync(() => hooks.ReleaseAsync(name, CancellationToken.None)).ConfigureAwait(false);
        var callbacks = rolledBack[rollbackStart..];
        committed.RemoveRange(commitStart, committed.Count - commitStart);
        rolledBack.RemoveRange(rollbackStart, callbacks.Count);
        var errors = await CollectAsync(OrderRollbacks(callbacks), CancellationToken.None).ConfigureAwait(false);
        ThrowWithFailure(failure, errors);
    }

    private void EnsureActive()
    {
        if (completed)
            throw new InvalidOperationException("Cannot register a callback after the transaction has completed.");
    }

    private async Task CompleteAsync(Func<DatabaseTransaction, Task> work, CancellationToken cancellationToken)
    {
        var previous = Active.Value;
        Active.Value = this;
        Exception? failure = null;
        try
        {
            await work(this).ConfigureAwait(false);
            await hooks.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            failure = exception;
        }
        finally
        {
            Active.Value = previous;
            completed = true;
        }

        if (failure is not null)
        {
            await RollbackOuterAsync(failure).ConfigureAwait(false);
            return;
        }

        await SuppressAsync(hooks.CloseAsync).ConfigureAwait(false);
        await RunAllAsync(committed, cancellationToken).ConfigureAwait(false);
    }

    private async Task RollbackOuterAsync(Exception failure)
    {
        if (!hooks.IsCompleted())
            await SuppressAsync(() => hooks.RollbackAsync(CancellationToken.None)).ConfigureAwait(false);
        await SuppressAsync(hooks.CloseAsync).ConfigureAwait(false);
        var errors = await CollectAsync(OrderRollbacks(rolledBack), CancellationToken.None).ConfigureAwait(false);
        ThrowWithFailure(failure, errors);
    }

    private static IEnumerable<Func<CancellationToken, Task>> OrderRollbacks(List<(int Level, Func<CancellationToken, Task> Callback)> callbacks) =>
        callbacks.OrderByDescending(entry => entry.Level).Select(entry => entry.Callback);

    private static async Task SuppressAsync(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Preserve the original transaction failure.
        }
    }

    private static async Task<List<Exception>> CollectAsync(IEnumerable<Func<CancellationToken, Task>> callbacks, CancellationToken cancellationToken)
    {
        List<Exception> errors = [];
        foreach (var callback in callbacks.ToArray())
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
        return errors;
    }

    private static async Task RunAllAsync(List<Func<CancellationToken, Task>> callbacks, CancellationToken cancellationToken)
    {
        var errors = await CollectAsync(callbacks, cancellationToken).ConfigureAwait(false);
        if (errors.Count == 1)
            ExceptionDispatchInfo.Throw(errors[0]);
        if (errors.Count > 1)
            throw new AggregateException(errors);
    }

    private static void ThrowWithFailure(Exception failure, List<Exception> callbackErrors)
    {
        if (callbackErrors.Count == 0)
            ExceptionDispatchInfo.Throw(failure);
        throw new AggregateException([failure, .. callbackErrors]);
    }

    internal sealed record Hooks(
        Func<bool> IsCompleted,
        Func<CancellationToken, Task> CommitAsync,
        Func<CancellationToken, Task> RollbackAsync,
        Func<Task> CloseAsync,
        Func<string, CancellationToken, Task> SaveAsync,
        Func<string, CancellationToken, Task> ReleaseAsync,
        Func<string, CancellationToken, Task> RollbackSavepointAsync)
    {
        public static Hooks For(NpgsqlConnection connection, NpgsqlTransaction transaction) => new(
            () => transaction.Connection is null,
            transaction.CommitAsync,
            transaction.RollbackAsync,
            connection.CloseAsync,
            transaction.SaveAsync,
            transaction.ReleaseAsync,
            transaction.RollbackAsync);
    }
}
