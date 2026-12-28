using Larasharp.Framework.Queue;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Unit.Queue;

public sealed class ScheduledConnectionTests
{
    [Fact]
    public Task RejectsForeignConnectionsBeforePackaging() => Harness.QueueAsync(Harness.Memory, (harness, first) =>
    {
        var foreign = harness.Manager().Connection(null);
        Assert.Throws<ArgumentException>("connection", () => first.ScheduledJobs.Package(new UniqueJob { Key = "test" }, foreign, null));
        return Task.CompletedTask;
    });

    [Fact]
    public Task RejectsForeignConnectionsBeforeDispatch() => Harness.QueueAsync(Harness.Memory, async (harness, first) =>
    {
        var foreign = harness.Manager().Connection(null);
        var jobs = first.ScheduledJobs;
        var own = first.Connection(null);
        var payload = jobs.Package(new UniqueJob { Key = "test" }, own, null);
        var started = false;
        var token = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<ArgumentException>("connection", () =>
            jobs.SendAsync(payload, foreign, new DispatchOptions(), null, () => started = true, token)).ConfigureAwait(false);
        Assert.False(started);
        Assert.True(await jobs.SendAsync(payload, own, new DispatchOptions(), null, () => started = true, token).ConfigureAwait(false));
        Assert.True(started);
    });

    [Fact]
    public Task RejectsForeignConnectionsBeforeCheckingRollback() => Harness.QueueAsync(Harness.Memory, (harness, first) =>
    {
        var foreign = harness.Manager().Connection(null);
        Assert.Throws<ArgumentException>("connection", () => first.ScheduledJobs.LockRollsBack(foreign, new InvalidOperationException()));
        return Task.CompletedTask;
    });
}
