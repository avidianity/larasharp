using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Queue.Middleware;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Queue;
using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Unit.Queue;

public sealed class QueueBoundaryTests
{
    [Fact]
    public void NullEnvelopeAndNullJobDataAreRejected()
    {
        var registry = new JobRegistry().Add(typeof(RecordJob));
        var name = JobRegistry.NameOf(typeof(RecordJob));
        Assert.Throws<JsonException>(() => PayloadJson.Read("null"));
        Assert.Throws<JsonException>(() => registry.Deserialize(name, "null"));
        Assert.Throws<KeyNotFoundException>(() => registry.Deserialize("unknown", "{}"));
    }

    [Fact]
    public void MissingDefaultNamesTheMisconfiguredConnection()
    {
        var setup = new QueueSetup
        {
            Default = "missing",
            Connections = [],
            Registry = new JobRegistry(),
            Atomics = new MemoryAtomicStore(new Clock()),
        };
        var error = Assert.Throws<ArgumentException>("name", () => new QueueManager(setup));
        Assert.Contains("missing", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public Task MissingBatchStoreRejectsBatchBeforeDispatch() => Harness.QueueAsync(Harness.Memory, async (_, queue) =>
    {
        var batch = new BatchDispatch("reports", [new RecordJob { Name = "first" }]);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            queue.BatchAsync(batch, new DispatchOptions(), Harness.Token)).ConfigureAwait(true);
        Assert.Equal(0, await queue.SizeAsync(null, null, Harness.Token).ConfigureAwait(true));
    });

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public Task RejectsNonPositiveJobTimeout(int seconds) => Harness.QueueAsync(Harness.Memory, async (_, queue) =>
    {
        await Assert.ThrowsAsync<ArgumentException>("job", () =>
            queue.DispatchAsync(new SlowJob { Limit = TimeSpan.FromSeconds(seconds) }, Harness.Token)).ConfigureAwait(true);
    });

    [Fact]
    public async Task ReleasesUniqueAndOverlapLocksWhenSyncScopeOrDeserializationFails()
    {
        var time = new Clock();
        var atomics = new MemoryAtomicStore(time);
        var failScope = true;
        QueueManager? queue = null;
        queue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("sync", new SyncQueueDriver())],
            Default = "sync",
            Registry = JobDiscovery.Discover(typeof(Harness).Assembly),
            Time = time,
            Atomics = atomics,
            RunInScope = action => failScope ? throw new InvalidOperationException("scope failed") : action(queue!),
        });

        var connection = queue.Connection("sync");
        await AssertSyncFailureUnlocksAsync<InvalidOperationException>(
            queue.Package(new UniqueJob { Key = "sync-scope" }, connection, null) with
            {
                Overlap = new JobLock("overlap:sync-scope", "owner-1", TimeSpan.FromMinutes(5)),
            }).ConfigureAwait(true);

        failScope = false;
        await AssertSyncFailureUnlocksAsync<JsonException>(
            queue.Package(new UniqueJob { Key = "sync-json" }, connection, null) with
            {
                Data = "not-json",
                Overlap = new JobLock("overlap:sync-json", "owner-2", TimeSpan.FromMinutes(5)),
            }).ConfigureAwait(true);

        async Task AssertSyncFailureUnlocksAsync<TException>(JobPayload payload) where TException : Exception
        {
            Assert.True(await atomics.LockAsync(payload.Overlap!.Key, payload.Overlap.Owner, payload.Overlap.Ttl, Harness.Token).ConfigureAwait(true));
            await Assert.ThrowsAsync<TException>(() =>
                queue.PushAsync(payload, connection, TimeSpan.Zero, Harness.Token)).ConfigureAwait(true);
            Assert.True(await atomics.LockAsync(payload.Unique!.Key, "other", TimeSpan.FromMinutes(5), Harness.Token).ConfigureAwait(true));
            Assert.True(await atomics.LockAsync(payload.Overlap.Key, "other", TimeSpan.FromMinutes(5), Harness.Token).ConfigureAwait(true));
        }
    }

    [Fact]
    public Task ThrottlesExceptionsReleasesForRemainingWindowTtl() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var queue = harness.Manager();
        var middleware = new ThrottlesExceptions("remaining", 2, TimeSpan.FromMinutes(5));
        var payload = queue.Package(new RecordJob { Name = "x" }, queue.Connection(null), null);

        await middleware.HandleAsync(new JobContext(payload, "main", queue.Runtime, Harness.Token),
            () => throw new InvalidOperationException("first")).ConfigureAwait(true);

        harness.Time.Advance(TimeSpan.FromMinutes(2));
        await middleware.HandleAsync(new JobContext(payload, "main", queue.Runtime, Harness.Token),
            () => throw new InvalidOperationException("second")).ConfigureAwait(true);

        harness.Time.Advance(TimeSpan.FromMinutes(1));
        var throttled = new JobContext(payload, "main", queue.Runtime, Harness.Token);
        await middleware.HandleAsync(throttled, () => Task.CompletedTask).ConfigureAwait(true);
        Assert.Equal(TimeSpan.FromMinutes(2), throttled.ReleaseDelay);

        harness.Time.Advance(TimeSpan.FromMinutes(2));
        var recovered = new JobContext(payload, "main", queue.Runtime, Harness.Token);
        await middleware.HandleAsync(recovered, () => Task.CompletedTask).ConfigureAwait(true);
        Assert.Null(recovered.ReleaseDelay);
    });
}
