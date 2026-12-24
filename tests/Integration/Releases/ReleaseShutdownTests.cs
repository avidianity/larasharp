using Larasharp.Framework.Queue;
using Larasharp.Tests.Integration.Tenancy;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Integration.Releases;

/// <summary>Stops a real worker and a real scheduler with SIGTERM, and continues with a second release of the same instance.</summary>
[Trait("Category", "Integration")]
public sealed class ReleaseShutdownTests
{
    private const string Environment = "QUEUE_CONNECTION=database\nAPP_INSTANCE=cell-a\n";

    private static CancellationToken Token => TenancyWorkspace.Token;

    [UnixDatabaseFact]
    public Task AStoppedWorkerFinishesItsJobAndLeavesTheRestToTheNextRelease() => RunAsync(async app =>
    {
        await app.UseAsync(async services =>
        {
            var queue = services.GetRequiredService<QueueManager>();
            await queue.DispatchAsync(new HoldJob { Name = "first", Milliseconds = 2000 }, Token).ConfigureAwait(false);
            await queue.DispatchAsync(new HoldJob { Name = "second" }, Token).ConfigureAwait(false);
        }).ConfigureAwait(false);
        var old = ReleaseProcess.Start(app, "old", "queue:work");
        await using (old.ConfigureAwait(false))
        {
            await old.WaitForAsync("old: start first 1").ConfigureAwait(false);
            old.Terminate();
            await old.ExitsAsync().ConfigureAwait(false);
        }
        Assert.Equal(["old: start first 1", "old: end first"], Read(app));

        var next = ReleaseProcess.Start(app, "new", "queue:work", "--stop-when-empty");
        await using (next.ConfigureAwait(false))
            await next.ExitsAsync().ConfigureAwait(false);

        Assert.Equal(["old: start first 1", "old: end first", "new: start second 1", "new: end second"], Read(app));
        await app.UseAsync(async services =>
            Assert.Empty(await services.GetRequiredService<QueueManager>().Failed.ListAsync(null, Token).ConfigureAwait(false))).ConfigureAwait(false);
    });

    [UnixDatabaseFact]
    public Task AStoppedSchedulerFinishesItsTaskAndLeavesTheRestOfTheMinuteToTheNextRelease() => RunAsync(async app =>
    {
        await WaitForRoomInTheMinuteAsync().ConfigureAwait(false);
        var old = ReleaseProcess.Start(app, "old", "schedule:work");
        await using (old.ConfigureAwait(false))
        {
            await old.WaitForAsync("old: start slow").ConfigureAwait(false);
            var next = ReleaseProcess.Start(app, "new", "schedule:work");
            await using (next.ConfigureAwait(false))
            {
                old.Terminate();
                await old.ExitsAsync().ConfigureAwait(false);
                await next.WaitForAsync("new: after").ConfigureAwait(false);
                next.Terminate();
                await next.ExitsAsync().ConfigureAwait(false);
            }
        }

        Assert.Equal(["new: after", "old: end slow", "old: start slow"], Read(app).Order(StringComparer.Ordinal));
    });

    [UnixDatabaseFact]
    public Task AnIdleWorkerAndAnIdleSchedulerStopAtOnce() => RunAsync(async app =>
    {
        var worker = ReleaseProcess.Start(app, "old", "queue:work", "--sleep=60");
        await using var workerLifetime = worker.ConfigureAwait(false);
        await app.UseAsync(services => services.GetRequiredService<QueueManager>().DispatchAsync(new HoldJob { Name = "only" }, Token)).ConfigureAwait(false);
        var scheduler = ReleaseProcess.Start(app, "old", "schedule:work");
        await using var schedulerLifetime = scheduler.ConfigureAwait(false);
        await scheduler.WaitForAsync("old: after").ConfigureAwait(false);
        await worker.WaitForAsync("old: end only").ConfigureAwait(false);

        worker.Terminate();
        scheduler.Terminate();

        await worker.ExitsAsync().WaitAsync(TimeSpan.FromSeconds(20), Token).ConfigureAwait(false);
        await scheduler.ExitsAsync().WaitAsync(TimeSpan.FromSeconds(20), Token).ConfigureAwait(false);
    });

    /// <summary>Both releases must work in the same minute.</summary>
    private static async Task WaitForRoomInTheMinuteAsync()
    {
        var second = DateTimeOffset.UtcNow.Second;
        if (second >= 35)
            await Task.Delay(TimeSpan.FromSeconds(60 - second), Token).ConfigureAwait(false);
    }

    private static string[] Read(TenancyWorkspace app) => new ReleaseJournal(app.Root).Read();

    private static Task RunAsync(Func<TenancyWorkspace, Task> test) => TenancyDrivers.RunAsync("pgsql", async app =>
        await test(app).ConfigureAwait(false), Environment, new JobTypes());
}
