using Larasharp.Framework.Database;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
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

        var (error, commitCallbackRan, rollbackCallbackRan) = await RunFailingCommitAsync<InvalidDataException>(hooks);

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

    [Fact]
    public async Task CloseFailureAfterCommitStillRunsAfterCommitCallbacks()
    {
        var commitCallbackRan = false;
        var hooks = DefaultHooks(closeAsync: () => throw new IOException("close failed"));

        await DatabaseTransaction.RunForTestAsync(hooks, tx =>
        {
            tx.AfterCommit(_ =>
            {
                commitCallbackRan = true;
                return Task.CompletedTask;
            });
            return Task.CompletedTask;
        }, Token);

        Assert.True(commitCallbackRan);
    }

    [Fact]
    public async Task PreCommitFailureWhenTransactionIsNotCompletedRollsBack()
    {
        var rollbackCalls = 0;
        var closeCalls = 0;
        var hooks = DefaultHooks(
            isCompleted: () => false,
            commitAsync: _ => throw new OperationCanceledException("cancelled before commit"),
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

        var (_, commitCallbackRan, rollbackCallbackRan) = await RunFailingCommitAsync<OperationCanceledException>(hooks);

        Assert.Equal(1, rollbackCalls);
        Assert.Equal(1, closeCalls);
        Assert.False(commitCallbackRan);
        Assert.True(rollbackCallbackRan);
    }

    [Fact]
    public async Task OuterRollbackRunsNestedSavepointRollbackCallbacksBeforeOuter()
    {
        var events = new List<string>();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            DatabaseTransaction.RunForTestAsync(DefaultHooks(), async outer =>
            {
                outer.AfterRollback(_ => RecordAsync("outer-1"));
                await outer.NestedAsync(inner =>
                {
                    inner.AfterRollback(_ => RecordAsync("nested-1"));
                    inner.AfterRollback(_ => RecordAsync("nested-2"));
                    return Task.CompletedTask;
                }, Token).ConfigureAwait(true);
                outer.AfterRollback(_ => RecordAsync("outer-2"));
                throw new InvalidOperationException("outer failed");
            }, Token));

        Assert.Equal(["nested-1", "nested-2", "outer-1", "outer-2"], events);

        Task RecordAsync(string name)
        {
            events.Add(name);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task MultipleFailingAfterCommitCallbacksThrowAggregateException()
    {
        var thirdRan = false;

        var error = await Assert.ThrowsAsync<AggregateException>(() =>
            DatabaseTransaction.RunForTestAsync(DefaultHooks(), tx =>
            {
                tx.AfterCommit(_ => throw new InvalidOperationException("first"));
                tx.AfterCommit(_ => throw new IOException("second"));
                tx.AfterCommit(_ =>
                {
                    thirdRan = true;
                    return Task.CompletedTask;
                });
                return Task.CompletedTask;
            }, Token));

        Assert.True(thirdRan);
        Assert.Equal(2, error.InnerExceptions.Count);
        Assert.IsType<InvalidOperationException>(error.InnerExceptions[0]);
        Assert.IsType<IOException>(error.InnerExceptions[1]);
    }

    [Fact]
    public async Task RetriesTransientFailuresAndRejectsInvalidOptionsOrUnsupportedSavepoints()
    {
        var attempts = 0;
        var committed = 0;
        await DatabaseTransaction.RunForTestWithRetriesAsync(
            () => DefaultHooks(),
            tx =>
            {
                attempts++;
                tx.AfterCommit(_ =>
                {
                    committed++;
                    return Task.CompletedTask;
                });
                if (attempts < 3)
                    throw new IOException("transient");
                return Task.CompletedTask;
            },
            new TransactionOptions(Attempts: 3, RetryDelay: TimeSpan.FromMilliseconds(1)),
            ex => ex is IOException,
            Token);
        Assert.Equal(3, attempts);
        Assert.Equal(1, committed);

        var nonTransientAttempts = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            DatabaseTransaction.RunForTestWithRetriesAsync(
                () => DefaultHooks(),
                _ =>
                {
                    nonTransientAttempts++;
                    throw new InvalidOperationException("fatal");
                },
                new TransactionOptions(Attempts: 3),
                ex => ex is IOException,
                Token));
        Assert.Equal(1, nonTransientAttempts);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            DatabaseTransaction.RunForTestWithRetriesAsync(() => DefaultHooks(), _ => Task.CompletedTask, new TransactionOptions(Attempts: 0), _ => true, Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            DatabaseTransaction.RunForTestWithRetriesAsync(() => DefaultHooks(), _ => Task.CompletedTask, new TransactionOptions(RetryDelay: TimeSpan.FromMilliseconds(-1)), _ => true, Token));

        var noSavepoints = DefaultHooks() with { SupportsSavepoints = false };
        await DatabaseTransaction.RunForTestAsync(noSavepoints, async outer =>
        {
            await Assert.ThrowsAsync<NotSupportedException>(() => outer.NestedAsync(_ => Task.CompletedTask, Token)).ConfigureAwait(true);
        }, Token);
    }

    [Fact]
    public async Task DoesNotRetryCommittedTransactionWhenAfterCommitThrowsTransientError()
    {
        var workRuns = 0;
        var commitRuns = 0;
        var error = await Assert.ThrowsAsync<IOException>(() =>
            DatabaseTransaction.RunForTestWithRetriesAsync(
                () => DefaultHooks(commitAsync: _ =>
                {
                    commitRuns++;
                    return Task.CompletedTask;
                }),
                tx =>
                {
                    workRuns++;
                    tx.AfterCommit(_ => throw new IOException("transient after-commit failure"));
                    return Task.CompletedTask;
                },
                new TransactionOptions(Attempts: 3),
                ex => ex is IOException,
                Token)).ConfigureAwait(true);

        Assert.Equal("transient after-commit failure", error.Message);
        Assert.Equal(1, workRuns);
        Assert.Equal(1, commitRuns);
    }

    [Fact]
    public async Task AmbientTransactionCurrentIsNullInsideAfterRollbackCallback()
    {
        ITransactionContext? observedDuringWork = null;
        ITransactionContext? observedInAfterRollback = null;
        DatabaseTransaction? observedDbTxInAfterRollback = null;
        var callbackRan = false;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            DatabaseTransaction.RunForTestAsync(DefaultHooks(), tx =>
            {
                observedDuringWork = AmbientTransaction.Current;
                tx.AfterRollback(_ =>
                {
                    callbackRan = true;
                    observedInAfterRollback = AmbientTransaction.Current;
                    observedDbTxInAfterRollback = DatabaseTransaction.Current;
                    return Task.CompletedTask;
                });
                throw new InvalidOperationException("rollback trigger");
            }, Token));

        Assert.NotNull(observedDuringWork);
        Assert.True(callbackRan);
        Assert.Null(observedInAfterRollback);
        Assert.Null(observedDbTxInAfterRollback);
        Assert.Null(AmbientTransaction.Current);
    }

    private static async Task<(TException Error, bool CommitRan, bool RollbackRan)> RunFailingCommitAsync<TException>(
        DatabaseTransaction.Hooks hooks)
        where TException : Exception
    {
        var commitRan = false;
        var rollbackRan = false;
        var error = await Assert.ThrowsAsync<TException>(() =>
            DatabaseTransaction.RunForTestAsync(hooks, tx =>
            {
                tx.AfterCommit(_ =>
                {
                    commitRan = true;
                    return Task.CompletedTask;
                });
                tx.AfterRollback(_ =>
                {
                    rollbackRan = true;
                    return Task.CompletedTask;
                });
                return Task.CompletedTask;
            }, Token)).ConfigureAwait(true);
        return (error, commitRan, rollbackRan);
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
