using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Contracts;

namespace Larasharp.Tests.Support.Queue;

/// <summary>
/// Keeps jobs in memory. A push and a pop look at the token after their change,
/// like a database client that is cancelled while the server commits.
/// </summary>
internal sealed class FakeQueueDriver : IQueueDriver
{
    private readonly Queue<JobPayload> pending = new();

    public StoreReach Reach { get; init; }

    public Func<JobPayload, Task>? OnPush { get; init; }

    public Func<Task>? OnPop { get; init; }

    public Func<ReservedJob, Task>? OnDelete { get; init; }

    public Func<ReservedJob, Task<bool>>? OnDeleteOwned { get; init; }

    public bool RequeueOnRelease { get; init; }

    public bool JoinsTransactions => false;

    public async Task PushAsync(JobPayload payload, DateTimeOffset availableAt, CancellationToken cancellationToken)
    {
        if (OnPush is not null)
            await OnPush(payload).ConfigureAwait(false);
        pending.Enqueue(payload);
        cancellationToken.ThrowIfCancellationRequested();
    }

    public async Task<ReservedJob?> PopAsync(IReadOnlyList<string> queues, TimeSpan retryAfter, CancellationToken cancellationToken)
    {
        if (OnPop is not null)
            await OnPop().ConfigureAwait(false);
        if (pending.Count == 0)
            return null;
        var payload = pending.Dequeue();
        cancellationToken.ThrowIfCancellationRequested();
        var reserved = payload with { Attempts = payload.Attempts + 1 };
        return new ReservedJob(reserved, PayloadJson.Write(reserved), 0, DateTimeOffset.UnixEpoch);
    }

    public Task DeleteAsync(ReservedJob job, CancellationToken cancellationToken) =>
        OnDelete is not null ? OnDelete(job) : Task.CompletedTask;

    public async Task<bool> DeleteOwnedAsync(ReservedJob job, CancellationToken cancellationToken)
    {
        if (OnDeleteOwned is not null)
            return await OnDeleteOwned(job).ConfigureAwait(false);
        await DeleteAsync(job, cancellationToken).ConfigureAwait(false);
        return true;
    }

    public Task ReleaseAsync(ReservedJob job, DateTimeOffset availableAt, CancellationToken cancellationToken)
    {
        if (RequeueOnRelease)
            pending.Enqueue(job.Payload);
        return Task.CompletedTask;
    }

    public Task PostponeAsync(ReservedJob job, DateTimeOffset availableAt, CancellationToken cancellationToken)
    {
        pending.Enqueue(job.Payload with { Attempts = job.Payload.Attempts - 1 });
        return Task.CompletedTask;
    }

    public Task<long> SizeAsync(string queue, CancellationToken cancellationToken) => Task.FromResult<long>(pending.Count);

    public Task ClearAsync(string queue, CancellationToken cancellationToken)
    {
        pending.Clear();
        return Task.CompletedTask;
    }
}
