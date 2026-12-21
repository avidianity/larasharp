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
            if (index >= 0 && batches[index].CancelledAt is null)
                batches[index] = batches[index] with { CancelledAt = time.GetUtcNow() };
        }
        return Task.CompletedTask;
    }

    public Task<int> PruneAsync(DateTimeOffset before, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
            return Task.FromResult(batches.RemoveAll(batch => batch.FinishedAt is { } finished && finished < before));
    }

    Task IBatchStore.CreateAsync(Guid id, string name, int total, BatchOptions options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
            batches.Add(new JobBatch(id, name, total, total, 0, [], options, time.GetUtcNow(), null, null));
        return Task.CompletedTask;
    }

    Task<BatchCounts?> IBatchStore.RecordSuccessAsync(Guid id, Guid jobId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Transition(id, prior =>
        {
            var pending = prior.PendingJobs - 1;
            var finished = prior.PendingJobs - prior.FailedJobs > 0 && pending - prior.FailedJobs == 0;
            var completed = prior.PendingJobs > 0 && pending == 0 && prior.FailedJobs == 0;
            var updated = prior with { PendingJobs = pending, FinishedAt = finished ? time.GetUtcNow() : prior.FinishedAt };
            return (updated, new BatchCounts(pending, prior.FailedJobs, false, finished, completed));
        }));
    }

    Task<BatchCounts?> IBatchStore.RecordFailureAsync(Guid id, Guid jobId, bool cancel, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Transition(id, prior =>
        {
            var failed = prior.FailedJobs + 1;
            var finished = prior.PendingJobs - prior.FailedJobs > 0 && prior.PendingJobs - failed == 0;
            var now = time.GetUtcNow();
            var updated = prior with
            {
                FailedJobs = failed,
                FailedJobIds = [.. prior.FailedJobIds, jobId],
                CancelledAt = cancel && prior.CancelledAt is null ? now : prior.CancelledAt,
                FinishedAt = finished ? now : prior.FinishedAt,
            };
            return (updated, new BatchCounts(prior.PendingJobs, failed, prior.FailedJobs == 0 && failed == 1, finished, false));
        }));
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
