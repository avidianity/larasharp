using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Contracts;

namespace Larasharp.Tests.Support.Queue;

internal sealed class FakeQueueDriver : IQueueDriver
{
    private readonly Queue<JobPayload> pending = new();

    public Func<JobPayload, Task>? OnPush { get; init; }

    public Func<Task>? OnPop { get; init; }

    public Func<ReservedJob, Task>? OnDelete { get; init; }

    public bool JoinsTransactions => false;

    public async Task PushAsync(JobPayload payload, DateTimeOffset availableAt, CancellationToken cancellationToken)
    {
        if (OnPush is not null)
            await OnPush(payload).ConfigureAwait(false);
        pending.Enqueue(payload);
    }

    public async Task<ReservedJob?> PopAsync(IReadOnlyList<string> queues, TimeSpan retryAfter, CancellationToken cancellationToken)
    {
        if (OnPop is not null)
            await OnPop().ConfigureAwait(false);
        if (pending.Count == 0)
            return null;
        var payload = pending.Dequeue();
        var reserved = payload with { Attempts = payload.Attempts + 1 };
        return new ReservedJob(reserved, PayloadJson.Write(reserved), 0, DateTimeOffset.UnixEpoch);
    }

    public Task DeleteAsync(ReservedJob job, CancellationToken cancellationToken) =>
        OnDelete is not null ? OnDelete(job) : Task.CompletedTask;

    public Task ReleaseAsync(ReservedJob job, DateTimeOffset availableAt, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<long> SizeAsync(string queue, CancellationToken cancellationToken) => Task.FromResult<long>(pending.Count);

    public Task ClearAsync(string queue, CancellationToken cancellationToken) => Task.CompletedTask;
}
