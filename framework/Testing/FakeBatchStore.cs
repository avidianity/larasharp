using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Contracts;

namespace Larasharp.Framework.Testing;

internal sealed class FakeBatchStore : IBatchStore
{
    private readonly Lock gate = new();
    private readonly List<JobBatch> batches = [];
    private TimeProvider time = TimeProvider.System;

    public void SetTime(TimeProvider provider)
    {
        lock (gate)
            time = provider;
    }

    public IReadOnlyList<JobBatch> Snapshot()
    {
        lock (gate)
            return [.. batches];
    }

    public Task<JobBatch?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
            return Task.FromResult(batches.Find(batch => batch.Id == id));
    }

    public Task CancelAsync(Guid id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            var index = batches.FindIndex(batch => batch.Id == id);
            if (index >= 0)
            {
                var prior = batches[index];
                var now = time.GetUtcNow();
                batches[index] = prior with
                {
                    CancelledAt = prior.CancelledAt ?? now,
                    FinishedAt = prior.FinishedAt ?? now,
                };
            }
        }
        return Task.CompletedTask;
    }

    public Task<int> PruneAsync(DateTimeOffset before, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
            return Task.FromResult(batches.RemoveAll(batch =>
                batch.FinishedAt is { } finished && finished < before && batch.PendingJobs <= batch.FailedJobs));
    }

    internal Task<JobBatch?> AddJobsAsync(Guid id, int additionalJobs, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(additionalJobs, 0);
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            var index = batches.FindIndex(batch => batch.Id == id);
            if (index < 0)
                return Task.FromResult<JobBatch?>(null);
            var prior = batches[index];
            if (prior.CancelledAt is not null || prior.FinishedAt is not null)
                return Task.FromResult<JobBatch?>(null);
            var updated = prior with
            {
                TotalJobs = prior.TotalJobs + additionalJobs,
                PendingJobs = prior.PendingJobs + additionalJobs,
            };
            batches[index] = updated;
            return Task.FromResult<JobBatch?>(updated);
        }
    }

    Task IBatchStore.CreateAsync(Guid id, string name, int total, BatchOptions options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
            batches.Add(new JobBatch(id, name, total, total, 0, [], options, time.GetUtcNow(), null, null));
        return Task.CompletedTask;
    }

    Task<JobBatch?> IBatchStore.AddAsync(Guid id, int additionalJobs, CancellationToken cancellationToken) =>
        AddJobsAsync(id, additionalJobs, cancellationToken);

    Task<BatchCounts?> IBatchStore.RecordSuccessAsync(Guid id, Guid jobId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Transition(id, prior =>
        {
            var pending = Math.Max(prior.PendingJobs - 1, 0);
            var wasFailed = prior.FailedJobIds.Contains(jobId);
            var failed = wasFailed ? Math.Max(prior.FailedJobs - 1, 0) : prior.FailedJobs;
            IReadOnlyList<Guid> failedIds = wasFailed
                ? [.. prior.FailedJobIds.Where(existing => existing != jobId)]
                : prior.FailedJobIds;
            var finishedAt = prior.FinishedAt ?? (pending - failed <= 0 ? time.GetUtcNow() : null);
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
        return Task.FromResult(Transition(id, prior =>
        {
            var alreadyFailed = prior.FailedJobIds.Contains(jobId);
            var failed = alreadyFailed ? prior.FailedJobs : prior.FailedJobs + 1;
            IReadOnlyList<Guid> failedIds = alreadyFailed ? prior.FailedJobIds : [.. prior.FailedJobIds, jobId];
            var now = time.GetUtcNow();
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

    private BatchCounts? Transition(Guid id, Func<JobBatch, (JobBatch Updated, BatchCounts Counts)> apply)
    {
        lock (gate)
        {
            var index = batches.FindIndex(batch => batch.Id == id);
            if (index < 0)
                return null;
            var (updated, counts) = apply(batches[index]);
            batches[index] = updated;
            return counts;
        }
    }
}
