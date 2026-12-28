using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Contracts;

namespace Larasharp.Tests.PackageAuthor;

/// <summary>Exercises the public payload format before handing each job to durable storage.</summary>
internal sealed class ExampleQueue(IQueueDriver storage) : IQueueDriver
{
    public StoreReach Reach => storage.Reach;
    public bool JoinsTransactions => storage.JoinsTransactions;

    public Task PushAsync(JobPayload payload, TimeSpan delay, CancellationToken cancellationToken) =>
        storage.PushAsync(PayloadJson.Read(PayloadJson.Write(payload)), delay, cancellationToken);

    public Task<ReservedJob?> PopAsync(IReadOnlyList<string> queues, TimeSpan retryAfter, CancellationToken cancellationToken) =>
        storage.PopAsync(queues, retryAfter, cancellationToken);

    public Task DeleteAsync(ReservedJob job, CancellationToken cancellationToken) => storage.DeleteAsync(job, cancellationToken);

    public Task<bool> DeleteOwnedAsync(ReservedJob job, CancellationToken cancellationToken) =>
        storage.DeleteOwnedAsync(job, cancellationToken);

    public Task ReleaseAsync(ReservedJob job, TimeSpan delay, CancellationToken cancellationToken) =>
        storage.ReleaseAsync(job, delay, cancellationToken);

    public Task PostponeAsync(ReservedJob job, TimeSpan delay, CancellationToken cancellationToken) =>
        storage.PostponeAsync(job, delay, cancellationToken);

    public Task<long> SizeAsync(string queue, CancellationToken cancellationToken) => storage.SizeAsync(queue, cancellationToken);

    public Task ClearAsync(string queue, CancellationToken cancellationToken) => storage.ClearAsync(queue, cancellationToken);
}
