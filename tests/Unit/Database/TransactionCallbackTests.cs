using Larasharp.Framework.Database;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

public sealed class TransactionCallbackTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RejectsNullCallbacksAndPostCompletionRegistration()
    {
        DatabaseTransaction? captured = null;
        await DatabaseTransaction.RunForTestAsync(DefaultHooks(), tx =>
        {
            captured = tx;
            Assert.Throws<ArgumentNullException>("callback", () => tx.AfterCommit(null!));
            Assert.Throws<ArgumentNullException>("callback", () => tx.AfterRollback(null!));
            return Task.CompletedTask;
        }, Token);
        Assert.NotNull(captured);
        Assert.Throws<InvalidOperationException>(() => captured.AfterCommit(_ => Task.CompletedTask));
        Assert.Throws<InvalidOperationException>(() => captured.AfterRollback(_ => Task.CompletedTask));
    }

    [Fact]
    public async Task CommitFailureWhenTransactionIsCompletedSkipsRollbackClosesConnectionAndRunsRollbackCallbacks()
    {
        var completed = false;
        var rollbackCalls = 0;
        var closeCalls = 0;
        var commitCallbackRan = false;
        var rollbackCallbackRan = false;
        var hooks = DefaultHooks(
            isCompleted: () => completed,
            commitAsync: _ =>
            {
                completed = true;
                throw new InvalidDataException("deferred constraint violation");
            },
            rollbackAsync: _ =>
            {
                rollbackCalls++;
                return Task.CompletedTask;
            },
            closeAsync: () =>
            {
                closeCalls++;
                return Task.CompletedTask;
            });

        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            DatabaseTransaction.RunForTestAsync(hooks, tx =>
            {
                tx.AfterCommit(_ =>
                {
                    commitCallbackRan = true;
                    return Task.CompletedTask;
                });
                tx.AfterRollback(_ =>
                {
                    rollbackCallbackRan = true;
                    return Task.CompletedTask;
                });
                return Task.CompletedTask;
            }, Token));

        Assert.Equal("deferred constraint violation", error.Message);
        Assert.Equal(0, rollbackCalls);
        Assert.Equal(1, closeCalls);
        Assert.False(commitCallbackRan);
        Assert.True(rollbackCallbackRan);
    }

    [Fact]
    public async Task RollbackFailureDoesNotMaskOriginalException()
    {
        var closeCalls = 0;
        var rollbackCallbackRan = false;
        var hooks = DefaultHooks(
            rollbackAsync: _ => throw new IOException("connection dropped"),
            closeAsync: () =>
            {
                closeCalls++;
                return Task.CompletedTask;
            });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            DatabaseTransaction.RunForTestAsync(hooks, tx =>
            {
                tx.AfterRollback(_ =>
                {
                    rollbackCallbackRan = true;
                    return Task.CompletedTask;
                });
                throw new InvalidOperationException("work failed");
            }, Token));

        Assert.Equal("work failed", error.Message);
        Assert.Equal(1, closeCalls);
        Assert.True(rollbackCallbackRan);
    }

    [Fact]
    public async Task AfterRollbackFailurePreservesOriginalExceptionInAggregate()
    {
        var error = await Assert.ThrowsAsync<AggregateException>(() =>
            DatabaseTransaction.RunForTestAsync(DefaultHooks(), tx =>
            {
                tx.AfterRollback(_ => throw new IOException("callback failed"));
                throw new InvalidOperationException("work failed");
            }, Token));

        Assert.Equal(2, error.InnerExceptions.Count);
        Assert.IsType<InvalidOperationException>(error.InnerExceptions[0]);
        Assert.IsType<IOException>(error.InnerExceptions[1]);
    }

    [Fact]
    public async Task NestedFailureAlwaysRemovesDiscardedCommitCallbacksEvenWhenSavepointRollbackFails()
    {
        var events = new List<string>();
        var hooks = DefaultHooks(
            rollbackSavepointAsync: (_, _) => throw new IOException("savepoint rollback failed"),
            releaseAsync: (_, _) => throw new IOException("savepoint release failed"));

        await DatabaseTransaction.RunForTestAsync(hooks, async outer =>
        {
            outer.AfterCommit(_ => RecordAsync("outer-commit"));
            var nestedError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                outer.NestedAsync(inner =>
                {
                    inner.AfterCommit(_ => RecordAsync("discarded-commit"));
                    inner.AfterRollback(_ =>
                    {
                        inner.AfterCommit(_ => RecordAsync("reentrant-commit"));
                        return RecordAsync("nested-rollback");
                    });
                    throw new InvalidOperationException("nested failed");
                }, Token)).ConfigureAwait(true);
            Assert.Equal("nested failed", nestedError.Message);
        }, Token);

        Assert.Equal(["nested-rollback", "outer-commit", "reentrant-commit"], events);

        Task RecordAsync(string name)
        {
            events.Add(name);
            return Task.CompletedTask;
        }
    }

    private static DatabaseTransaction.Hooks DefaultHooks(
        Func<bool>? isCompleted = null,
        Func<CancellationToken, Task>? commitAsync = null,
        Func<CancellationToken, Task>? rollbackAsync = null,
        Func<Task>? closeAsync = null,
        Func<string, CancellationToken, Task>? saveAsync = null,
        Func<string, CancellationToken, Task>? releaseAsync = null,
        Func<string, CancellationToken, Task>? rollbackSavepointAsync = null) =>
        new(
            isCompleted ?? (() => false),
            commitAsync ?? (_ => Task.CompletedTask),
            rollbackAsync ?? (_ => Task.CompletedTask),
            closeAsync ?? (() => Task.CompletedTask),
            saveAsync ?? ((_, _) => Task.CompletedTask),
            releaseAsync ?? ((_, _) => Task.CompletedTask),
            rollbackSavepointAsync ?? ((_, _) => Task.CompletedTask));
}
