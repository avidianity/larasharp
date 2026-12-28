using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Contracts;

namespace Larasharp.Framework.Queue.Drivers;

/// <summary>The <c>null</c> driver: it discards every job.</summary>
public class NullQueueDriver : IQueueDriver
{
    /// <inheritdoc />
    public StoreReach Reach => StoreReach.Process;

    /// <inheritdoc />
    public virtual bool NeedsFailedJobStore => false;

    /// <inheritdoc />
    public bool JoinsTransactions => false;

    /// <inheritdoc />
    public virtual Task PushAsync(JobPayload payload, TimeSpan delay, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task<ReservedJob?> PopAsync(IReadOnlyList<string> queues, TimeSpan retryAfter, CancellationToken cancellationToken) =>
        Task.FromResult<ReservedJob?>(null);

    /// <inheritdoc />
    public Task DeleteAsync(ReservedJob job, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task ReleaseAsync(ReservedJob job, TimeSpan delay, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task PostponeAsync(ReservedJob job, TimeSpan delay, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public virtual Task<long> SizeAsync(string queue, CancellationToken cancellationToken) => Task.FromResult(0L);

    /// <inheritdoc />
    public virtual Task ClearAsync(string queue, CancellationToken cancellationToken) => Task.CompletedTask;
}
