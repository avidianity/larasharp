using Larasharp.Framework.Foundation.Isolation;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Foundation.Exceptions;
using System.Data.Common;
using System.Runtime.ExceptionServices;

namespace Larasharp.Framework.Database;

/// <summary>
/// An ambient database transaction that queue writes join and that defers after-commit dispatches.
/// Nested calls on the same data source share the transaction using savepoints.
/// The transaction belongs to the isolation scope that opened it, so a nested call of another scope uses its own connection.
/// </summary>
public sealed class DatabaseTransaction : ITransactionContext
{
    private static readonly IsolatedFlow<DatabaseTransaction> Active = new();
    private readonly List<Func<CancellationToken, Task>> committed = [];
    private readonly List<(int Level, Func<CancellationToken, Task> Callback)> rolledBack = [];
    private readonly List<Func<CancellationToken, Task>> savepointRollbacks = [];
    private readonly Hooks hooks;
    private readonly string? owner = IsolationFlow.Current;
    private int depth;
    private bool completed;

    private DatabaseTransaction(DbDataSource dataSource, DbConnection connection, DbTransaction transaction, Hooks hooks)
    {
        DataSource = dataSource;
        Connection = connection;
        Transaction = transaction;
        this.hooks = hooks;
    }

    /// <summary>Gets the transaction active in the current asynchronous flow, if any.</summary>
    public static DatabaseTransaction? Current => Active.Current;

    /// <summary>Gets the data source the transaction belongs to.</summary>
    public DbDataSource DataSource { get; }

    object? ITransactionContext.Resource => DataSource;

    /// <summary>Gets the open connection.</summary>
    public DbConnection Connection { get; }

    /// <summary>Gets the underlying transaction.</summary>
    public DbTransaction Transaction { get; }

    public static Task RunAsync(DbDataSource dataSource, Func<DatabaseTransaction, Task> work, CancellationToken cancellationToken) =>
        RunAsync(dataSource, work, null, null, cancellationToken);

    public static async Task RunAsync(
        DbDataSource dataSource,
        Func<DatabaseTransaction, Task> work,
        TransactionOptions? options,
        Func<Exception, bool>? isTransient,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentNullException.ThrowIfNull(work);
        var resolved = options ?? TransactionOptions.Default;
        resolved.Validate();
        if (Current is { } outer && ReferenceEquals(outer.DataSource, dataSource))
        {
            if (resolved.IsolationLevel is not null || resolved.Attempts > 1)
                throw new InvalidOperationException("Nested transactions cannot override isolation level or retry attempts.");
            await outer.NestedAsync(work, cancellationToken).ConfigureAwait(false);
            return;
        }
        var afterCommit = await RunWithRetriesAsync(
            () => RunOuterAsync(dataSource, work, resolved, cancellationToken),
            resolved,
            isTransient,
            cancellationToken).ConfigureAwait(false);
        await RunAllAsync(afterCommit, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<T> RunAsync<T>(
        DbDataSource dataSource,
        Func<DatabaseTransaction, Task<T>> work,
        TransactionOptions? options = null,
        Func<Exception, bool>? isTransient = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        T result = default!;
        await RunAsync(dataSource, async tx =>
        {
            result = await work(tx).ConfigureAwait(false);
        }, options, isTransient, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>Registers a callback that runs after a successful commit.</summary>
    public void AfterCommit(Func<CancellationToken, Task> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        EnsureActive();
        committed.Add(callback);
    }

    /// <summary>Registers a callback that runs after a rollback.</summary>
    public void AfterRollback(Func<CancellationToken, Task> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        EnsureActive();
        rolledBack.Add((depth, callback));
    }

    internal void OnSavepointRollback(Func<CancellationToken, Task> callback)
    {
        EnsureActive();
        savepointRollbacks.Add(callback);
    }

    internal static async Task RunForTestAsync(Hooks hooks, Func<DatabaseTransaction, Task> work, CancellationToken cancellationToken)
    {
        var afterCommit = await new DatabaseTransaction(null!, null!, null!, hooks)
            .CompleteAsync(work, cancellationToken).ConfigureAwait(false);
        await RunAllAsync(afterCommit, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task RunForTestWithRetriesAsync(
        Func<Hooks> hooksFactory,
        Func<DatabaseTransaction, Task> work,
        TransactionOptions options,
        Func<Exception, bool> isTransient,
        CancellationToken cancellationToken)
    {
        options.Validate();
        var afterCommit = await RunWithRetriesAsync(
            () => new DatabaseTransaction(null!, null!, null!, hooksFactory()).CompleteAsync(work, cancellationToken),
            options,
            isTransient,
            cancellationToken).ConfigureAwait(false);
        await RunAllAsync(afterCommit, cancellationToken).ConfigureAwait(false);
    }

    internal async Task NestedAsync(Func<DatabaseTransaction, Task> work, CancellationToken cancellationToken)
    {
        if (!hooks.SupportsSavepoints)
            throw new NotSupportedException("The active database driver does not support nested savepoints.");
        var name = $"nested_{Guid.NewGuid():N}";
        var commitStart = committed.Count;
        var rollbackStart = rolledBack.Count;
        var savepointRollbackStart = savepointRollbacks.Count;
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
        {
            savepointRollbacks.RemoveRange(savepointRollbackStart, savepointRollbacks.Count - savepointRollbackStart);
            return;
        }

        await SuppressAsync(() => hooks.RollbackSavepointAsync(name, CancellationToken.None)).ConfigureAwait(false);
        await SuppressAsync(() => hooks.ReleaseAsync(name, CancellationToken.None)).ConfigureAwait(false);
        var savepointCallbacks = savepointRollbacks[savepointRollbackStart..];
        savepointRollbacks.RemoveRange(savepointRollbackStart, savepointCallbacks.Count);
        var callbacks = rolledBack[rollbackStart..];
        committed.RemoveRange(commitStart, committed.Count - commitStart);
        rolledBack.RemoveRange(rollbackStart, callbacks.Count);
        for (var i = savepointCallbacks.Count - 1; i >= 0; i--)
            await SuppressAsync(() => savepointCallbacks[i](CancellationToken.None)).ConfigureAwait(false);
        var errors = await CollectAsync(OrderRollbacks(callbacks), CancellationToken.None).ConfigureAwait(false);
        ThrowWithFailure(failure, errors);
    }

    private static async Task<List<Func<CancellationToken, Task>>> RunOuterAsync(
        DbDataSource dataSource,
        Func<DatabaseTransaction, Task> work,
        TransactionOptions options,
        CancellationToken cancellationToken)
    {
        var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var transaction = options.IsolationLevel is { } level
                ? await connection.BeginTransactionAsync(level, cancellationToken).ConfigureAwait(false)
                : await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
                return await new DatabaseTransaction(dataSource, connection, transaction, Hooks.For(connection, transaction))
                    .CompleteAsync(work, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<T> RunWithRetriesAsync<T>(
        Func<Task<T>> attemptAction,
        TransactionOptions options,
        Func<Exception, bool>? isTransient,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await attemptAction().ConfigureAwait(false);
            }
            catch (Exception exception) when (attempt < options.Attempts && isTransient is not null && isTransient(exception))
            {
                if (options.RetryDelay is { } delay && delay > TimeSpan.Zero)
                    await Task.Delay(delay, options.Time ?? TimeProvider.System, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private void EnsureActive()
    {
        if (completed)
            throw new InvalidOperationException("Cannot register a callback after the transaction has completed.");
        if (!string.Equals(IsolationFlow.Current, owner, StringComparison.Ordinal))
            throw new IsolationScopeMismatchException("transaction");
    }

    private async Task<List<Func<CancellationToken, Task>>> CompleteAsync(Func<DatabaseTransaction, Task> work, CancellationToken cancellationToken)
    {
        var active = Active.Enter(this);
        IDisposable? ambient = null;
        Exception? failure = null;
        try
        {
            ambient = AmbientTransaction.Enter(this);
            await work(this).ConfigureAwait(false);
            await hooks.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            failure = exception;
        }
        finally
        {
            ambient?.Dispose();
            active.Dispose();
            completed = true;
        }

        if (failure is not null)
            await RollbackOuterAsync(failure).ConfigureAwait(false);

        await SuppressAsync(hooks.CloseAsync).ConfigureAwait(false);
        return committed;
    }

    private async Task RollbackOuterAsync(Exception failure)
    {
        // A transaction whose connection died throws already on the question whether it is completed.
        await SuppressAsync(() => hooks.IsCompleted() ? Task.CompletedTask : hooks.RollbackAsync(CancellationToken.None)).ConfigureAwait(false);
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
        public bool SupportsSavepoints { get; init; } = true;

        public static Hooks For(DbConnection connection, DbTransaction transaction) => new(
            () => transaction.Connection is null,
            transaction.CommitAsync,
            transaction.RollbackAsync,
            connection.CloseAsync,
            transaction.SaveAsync,
            transaction.ReleaseAsync,
            transaction.RollbackAsync)
        {
            SupportsSavepoints = transaction.SupportsSavepoints,
        };
    }
}
