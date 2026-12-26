using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue;

namespace Larasharp.Tests.Support.Events;

/// <summary>Simulates a worker crash after the job ran but before its delete reached the store.</summary>
internal sealed class LostDeleteDriver(IQueueDriver inner) : IQueueDriver
{
    public StoreReach Reach => inner.Reach;

    private int failures = 1;

    public bool JoinsTransactions => inner.JoinsTransactions;

    public Task PushAsync(JobPayload payload, DateTimeOffset availableAt, CancellationToken cancellationToken) =>
        inner.PushAsync(payload, availableAt, cancellationToken);

    public Task<ReservedJob?> PopAsync(IReadOnlyList<string> queues, TimeSpan retryAfter, CancellationToken cancellationToken) =>
        inner.PopAsync(queues, retryAfter, cancellationToken);

    public Task DeleteAsync(ReservedJob job, CancellationToken cancellationToken) =>
        Interlocked.Exchange(ref failures, 0) == 1
            ? throw new IOException("connection reset")
            : inner.DeleteAsync(job, cancellationToken);

    public Task ReleaseAsync(ReservedJob job, DateTimeOffset availableAt, CancellationToken cancellationToken) =>
        inner.ReleaseAsync(job, availableAt, cancellationToken);

    public Task PostponeAsync(ReservedJob job, DateTimeOffset availableAt, CancellationToken cancellationToken) =>
        inner.PostponeAsync(job, availableAt, cancellationToken);

    public Task<long> SizeAsync(string queue, CancellationToken cancellationToken) => inner.SizeAsync(queue, cancellationToken);

    public Task ClearAsync(string queue, CancellationToken cancellationToken) => inner.ClearAsync(queue, cancellationToken);
}
