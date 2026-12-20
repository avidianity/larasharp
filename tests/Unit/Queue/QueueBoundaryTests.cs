using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Locks;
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
}
