using Larasharp.Framework.Queue;
using Larasharp.Tests.Integration.Tenancy.Cells;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Integration.Releases;

/// <summary>Stops a real worker of a cell with SIGTERM while a job runs for a tenant.</summary>
[Trait("Category", "Integration")]
public sealed class CellShutdownTests
{
    private static CancellationToken Token => TenancyWorkspace.Token;

    [UnixDatabaseFact]
    public Task StoppingWorkerReportsItsJobAndThenDisappears() => CellApp.RunInCellAsync(async app =>
    {
        await app.Workspace.UseAsync(services => TenancyWorkspace.InTenantAsync(services, "aa", async tenant =>
        {
            var queue = tenant.GetRequiredService<QueueManager>();
            await queue.DispatchAsync(new HoldJob { Name = "first", Milliseconds = 4000 }, Token).ConfigureAwait(false);
            await queue.DispatchAsync(new HoldJob { Name = "second" }, Token).ConfigureAwait(false);
        })).ConfigureAwait(false);
        var worker = ReleaseProcess.Start(app.Workspace, "old", "queue:work");
        await using var lifetime = worker.ConfigureAwait(false);
        await worker.WaitForAsync("old: start first 1").ConfigureAwait(false);

        worker.Terminate();

        await worker.WaitUntilAsync(async () =>
            (await StateAsync().ConfigureAwait(false)).SequenceEqual(["queue stopping 1"])).ConfigureAwait(false);
        await worker.ExitsAsync().ConfigureAwait(false);
        Assert.Empty(await StateAsync().ConfigureAwait(false));
        Assert.Equal(["old: start first 1", "old: end first"], new ReleaseJournal(app.Workspace.Root).Read());
        Assert.Equal(["1"], await app.ExecuteAsync("select count(*) from framework.jobs").ConfigureAwait(false));

        Task<string[]> StateAsync() => app.ExecuteAsync("select role, state, cardinality(busy) from framework.cell_instances");
    }, new JobTypes());
}
