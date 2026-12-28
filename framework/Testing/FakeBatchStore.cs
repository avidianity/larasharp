using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Contracts;
using System.Runtime.CompilerServices;

namespace Larasharp.Framework.Testing;

internal sealed class FakeBatchStore : IBatchStore
{
    private readonly Lock gate = new();
    private readonly List<JobBatch> batches = [];
    private readonly ConditionalWeakTable<ITransactionContext, List<Action<List<JobBatch>>>> pending = new();
    private TimeProvider time = TimeProvider.System;

    public void SetTime(TimeProvider provider)
    {
        lock (gate)
            time = provider;
    }

    public IReadOnlyList<JobBatch> Snapshot()
    {
        lock (gate)
            return [.. View()];
    }

    public Task<JobBatch?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
            return Task.FromResult(View().Find(batch => batch.Id == id));
    }

    public Task CancelAsync(Guid id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = time.GetUtcNow();
        Change(id, prior => prior with
        {
            CancelledAt = prior.CancelledAt ?? now,
            FinishedAt = prior.FinishedAt ?? now,
        });
        return Task.CompletedTask;
    }

    public Task<int> PruneAsync(DateTimeOffset before, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Apply(items => items.RemoveAll(batch =>
            batch.FinishedAt is { } finished && finished < before && batch.PendingJobs <= batch.FailedJobs)));
    }

    internal Task<JobBatch?> AddJobsAsync(Guid id, int additionalJobs, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(additionalJobs, 0);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Change(id, prior => prior.CancelledAt is null && prior.FinishedAt is null
            ? prior with
            {
                TotalJobs = prior.TotalJobs + additionalJobs,
                PendingJobs = prior.PendingJobs + additionalJobs,
            }
            : null));
    }

    Task IBatchStore.CreateAsync(Guid id, string name, int total, BatchOptions options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var batch = new JobBatch(id, name, total, total, 0, [], options, time.GetUtcNow(), null, null);
        Apply(items =>
        {
            items.Add(batch);
            return batch;
        });
        return Task.CompletedTask;
    }

    Task<JobBatch?> IBatchStore.AddAsync(Guid id, int additionalJobs, CancellationToken cancellationToken) =>
        AddJobsAsync(id, additionalJobs, cancellationToken);

    Task<BatchCounts?> IBatchStore.RecordSuccessAsync(Guid id, Guid jobId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = time.GetUtcNow();
        return Task.FromResult(Transition<BatchCounts>(id, prior =>
        {
            var pending = Math.Max(prior.PendingJobs - 1, 0);
            var wasFailed = prior.FailedJobIds.Contains(jobId);
            var failed = wasFailed ? Math.Max(prior.FailedJobs - 1, 0) : prior.FailedJobs;
            IReadOnlyList<Guid> failedIds = wasFailed
                ? [.. prior.FailedJobIds.Where(existing => existing != jobId)]
                : prior.FailedJobIds;
            var finishedAt = prior.FinishedAt ?? (pending - failed <= 0 ? now : null);
            var newlyFinished = IsNewlyFinished(prior, pending, failed, finishedAt);
            var newlyCompleted = prior.PendingJobs > 0 && pending == 0 && failed == 0;
            var updated = prior with
            {
                PendingJobs = pending,
                FailedJobs = failed,
                FailedJobIds = failedIds,
                FinishedAt = finishedAt,
            };
            return (updated, new BatchCounts(pending, failed, false, newlyFinished, newlyCompleted));
        }));
    }

    Task<BatchCounts?> IBatchStore.RecordFailureAsync(Guid id, Guid jobId, bool cancel, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = time.GetUtcNow();
        return Task.FromResult(Transition<BatchCounts>(id, prior =>
        {
            var alreadyFailed = prior.FailedJobIds.Contains(jobId);
            var failed = alreadyFailed ? prior.FailedJobs : prior.FailedJobs + 1;
            IReadOnlyList<Guid> failedIds = alreadyFailed ? prior.FailedJobIds : [.. prior.FailedJobIds, jobId];
            var finishedAt = prior.FinishedAt ?? (cancel || prior.PendingJobs - failed <= 0 ? now : null);
            var newlyFinished = IsNewlyFinished(prior, prior.PendingJobs, failed, finishedAt);
            var updated = prior with
            {
                FailedJobs = failed,
                FailedJobIds = failedIds,
                CancelledAt = cancel && prior.CancelledAt is null ? now : prior.CancelledAt,
                FinishedAt = finishedAt,
            };
            return (updated, new BatchCounts(prior.PendingJobs, failed, prior.FailedJobs == 0 && failed == 1, newlyFinished, false));
        }));
    }

    private static bool IsNewlyFinished(JobBatch prior, int pending, int failed, DateTimeOffset? finishedAt)
    {
        var drained = prior.PendingJobs - prior.FailedJobs > 0 && pending - failed == 0;
        var finishedNow = prior.FinishedAt is null && finishedAt is not null;
        var alreadyCancelledByFailure = prior.CancelledAt is not null && prior.FailedJobs > 0;
        return finishedNow || (drained && !alreadyCancelledByFailure);
    }

    private JobBatch? Change(Guid id, Func<JobBatch, JobBatch?> update) =>
        Transition<JobBatch>(id, prior => update(prior) is { } batch ? (batch, batch) : (prior, null));

    private T? Transition<T>(Guid id, Func<JobBatch, (JobBatch Updated, T? Result)> update) where T : class =>
        Apply(items =>
        {
            var index = items.FindIndex(batch => batch.Id == id);
            if (index < 0)
                return null;
            var (updated, result) = update(items[index]);
            items[index] = updated;
            return result;
        });

    // Replay only this transaction's edits over the latest committed batches.
    private List<JobBatch> View()
    {
        if (AmbientTransaction.Current is not { } transaction)
            return batches;
        var view = new List<JobBatch>(batches);
        if (pending.TryGetValue(transaction, out var edits))
        {
            foreach (var edit in edits)
                edit(view);
        }
        return view;
    }

    private T Apply<T>(Func<List<JobBatch>, T> change)
    {
        lock (gate)
        {
            var result = change(View());
            if (result is null || AmbientTransaction.Current is not { } transaction)
                return result;
            var edits = pending.GetOrCreateValue(transaction);
            void Edit(List<JobBatch> items) => change(items);
            edits.Add(Edit);

            // Each callback belongs to the savepoint where the edit was made.
            Task Finish(bool commit)
            {
                lock (gate)
                {
                    edits.Remove(Edit);
                    if (edits.Count == 0)
                        pending.Remove(transaction);
                    if (commit)
                        Edit(batches);
                }
                return Task.CompletedTask;
            }

            transaction.AfterCommit(_ => Finish(true));
            transaction.AfterRollback(_ => Finish(false));
            return result;
        }
    }
}
