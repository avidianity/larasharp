using Larasharp.Framework.Queue;
using Larasharp.Framework.Scheduling;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Databases;
using Larasharp.Tests.Integration.Tenancy.Jobs;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Schedules;

[Trait("Category", "Integration")]
public sealed class TenantScheduleTests
{
    private static CancellationToken Token => TenancyWorkspace.Token;

    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    [DatabaseTheory, EveryQueue]
    public Task TaskRunsOnceInsideEachActiveTenant(string driver, string connection) => TenantQueue.RunAsync(driver, connection, async queue =>
    {
        await queue.Workspace.CreateTenantsAsync("cc", "dd").ConfigureAwait(false);
        await queue.Workspace.RunAsync("tenant:pause", "cc").ConfigureAwait(false);
        await queue.Workspace.RunAsync("tenant:close", "dd").ConfigureAwait(false);
        queue.Schedule().Write("report").PerTenant();
        queue.Schedule().Job(static () => new TenantJob { Name = "queued" }).PerTenant();
        queue.Schedule().Call("central", _ => Task.CompletedTask);

        Assert.Equal(
            [":central:ran", $"aa:{JobName}:ran", "aa:report:ran", $"bb:{JobName}:ran", "bb:report:ran"],
            (await queue.RunScheduleAsync().ConfigureAwait(false)).Results());
        await queue.DrainAsync().ConfigureAwait(false);

        await AssertItemsAsync(queue, ["aa report", "queued"], ["bb report", "queued"]).ConfigureAwait(false);
    });

    [DatabaseTheory, EveryQueue]
    public Task RacingSchedulersRunATaskOncePerTenant(string driver, string connection) => TenantQueue.RunAsync(driver, connection, async first =>
    {
        first.Schedule().Write("report").PerTenant().OnOneServer();
        var second = new ManualTimeModule();
        await first.Workspace.UseAsync(
            async services =>
            {
                services.GetRequiredService<Schedule>().Call("report", static _ => throw new InvalidOperationException("The first server has every lock.")).PerTenant().OnOneServer();
                var own = await first.RunScheduleAsync().ConfigureAwait(false);
                var other = await services.GetRequiredService<Scheduler>().RunAsync(Token).ConfigureAwait(false);
                Assert.Equal(["aa:report:ran", "bb:report:ran"], own.Results());
                Assert.Equal(["aa:report:another scheduler ran it", "bb:report:another scheduler ran it"], other.Results());

                second.Clock.Advance(Minute);
                first.Clock.Advance(Minute);
                var both = await Task.WhenAll(first.RunScheduleAsync(), first.Services.CreateScope().ServiceProvider.GetRequiredService<Scheduler>().RunAsync(Token)).ConfigureAwait(false);
                Assert.Equal(2, both.SelectMany(static runs => runs).Count(static run => run.Dispatched));
            },
            second).ConfigureAwait(false);

        await AssertItemsAsync(first, ["aa report", "aa report"], ["bb report", "bb report"]).ConfigureAwait(false);
    });

    [DatabaseTheory, EveryQueue]
    public Task LongRunBlocksOnlyItsOwnTenant(string driver, string connection) => TenantQueue.RunAsync(driver, connection, async queue =>
    {
        queue.Schedule().Write("report", code => code == "aa" && !queue.Journal.Started.Task.IsCompleted ? HangAsync(queue) : Task.CompletedTask)
            .PerTenant().WithoutOverlapping();
        var first = queue.RunScheduleAsync();
        await queue.Journal.Started.Task.WaitAsync(Token).ConfigureAwait(false);
        await EventuallyAsync(() => queue.EntriesOf("bb").Length == 1).ConfigureAwait(false);
        await queue.InTenantAsync("bb", async scoped => await EventuallyAsync(() => IsFreeAsync(scoped)).ConfigureAwait(false)).ConfigureAwait(false);

        queue.Clock.Advance(Minute);
        var second = await queue.Services.CreateScope().ServiceProvider.GetRequiredService<Scheduler>().RunAsync(Token).ConfigureAwait(false);
        Assert.Equal(["aa:report:previous run still going", "bb:report:ran"], second.Results());

        queue.Journal.Never.SetResult();
        Assert.Equal(["aa:report:ran", "bb:report:ran"], (await first.ConfigureAwait(false)).Results());
    });

    [DatabaseTheory, EveryQueue]
    public Task FailureInOneTenantDoesNotStopTheOthers(string driver, string connection) => TenantQueue.RunAsync(driver, connection, async queue =>
    {
        queue.Schedule().Write("report", static code => code == "aa" ? throw new TimeoutException(code) : Task.CompletedTask).PerTenant();
        queue.Schedule().Write("later").PerTenant();

        Assert.Equal(
            ["aa:later:ran", "aa:report:dispatch failed", "bb:later:ran", "bb:report:ran"],
            (await queue.RunScheduleAsync().ConfigureAwait(false)).Results());
    });

    [DatabaseTheory, EveryQueue]
    public Task TenantThatStopsDuringAPassRunsNoMoreTasks(string driver, string connection) => TenantQueue.RunAsync(driver, connection, async queue =>
    {
        await queue.Workspace.CreateTenantsAsync("cc").ConfigureAwait(false);
        queue.Schedule().Write("first", code => code switch
        {
            "aa" => queue.Workspace.RunAsync("tenant:pause", code),
            "bb" => queue.Workspace.RunAsync("tenant:close", code),
            _ => Task.CompletedTask,
        }).PerTenant();
        queue.Schedule().Write("second").PerTenant();
        queue.Schedule().Job(static () => new TenantJob { Name = "queued" }).PerTenant();

        const string stopped = "tenant is no longer active";
        Assert.Equal(
            [
                $"aa:{JobName}:{stopped}", "aa:first:ran", $"aa:second:{stopped}",
                $"bb:{JobName}:{stopped}", "bb:first:ran", $"bb:second:{stopped}",
                $"cc:{JobName}:ran", "cc:first:ran", "cc:second:ran",
            ],
            (await queue.RunScheduleAsync().ConfigureAwait(false)).Results());
        Assert.Equal(["first"], queue.EntriesOf("aa"));
        Assert.Equal(["first"], queue.EntriesOf("bb"));
    });

    [DatabaseTheory, EveryQueue]
    public Task WorkingSchedulerFollowsTheTenants(string driver, string connection) => TenantQueue.RunAsync(driver, connection, async queue =>
    {
        queue.Schedule().Write("report").PerTenant();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var work = queue.Scheduler().WorkAsync(stop.Token);
        await EventuallyAsync(() => queue.Journal.Entries.Count == 2).ConfigureAwait(false);

        await queue.Workspace.CreateTenantsAsync("cc").ConfigureAwait(false);
        await queue.Workspace.RunAsync("tenant:pause", "aa").ConfigureAwait(false);
        queue.Clock.Advance(Minute);
        await EventuallyAsync(() => queue.Journal.Entries.Count == 4).ConfigureAwait(false);

        await queue.Workspace.RunAsync("tenant:resume", "aa").ConfigureAwait(false);
        await queue.Workspace.RunAsync("tenant:close", "bb").ConfigureAwait(false);
        queue.Clock.Advance(Minute);
        await EventuallyAsync(() => queue.Journal.Entries.Count == 6).ConfigureAwait(false);
        await stop.CancelAsync().ConfigureAwait(false);
        await work.ConfigureAwait(false);

        Assert.Equal((2, 2, 2), (queue.EntriesOf("aa").Length, queue.EntriesOf("bb").Length, queue.EntriesOf("cc").Length));
    });

    [DatabaseTheory, EveryQueue]
    public Task PassKeepsFewTenantsOpen(string driver, string connection) => TenantQueue.RunAsync(driver, connection, async queue =>
    {
        await queue.Workspace.CreateTenantsAsync("cc", "dd", "ee", "ff").ConfigureAwait(false);
        var running = 0;
        var most = 0;
        var pool = queue.Services.GetRequiredService<TenantDatabasePool>();
        queue.Schedule().Write("report", async _ =>
        {
            var now = Interlocked.Increment(ref running);
            InterlockedMax(ref most, Math.Max(now, pool.OpenCount));
            await Task.Delay(50, Token).ConfigureAwait(false);
            Interlocked.Decrement(ref running);
        }).PerTenant();

        Assert.Equal(6, (await queue.RunScheduleAsync().ConfigureAwait(false)).Count(static run => run.Dispatched));
        Assert.InRange(most, 1, 4);
        Assert.Equal(0, pool.OpenCount);
    });

    private static string JobName => JobRegistry.NameOf(typeof(TenantJob));

    private static async Task HangAsync(TenantQueue queue)
    {
        queue.Journal.Started.SetResult();
        await queue.Journal.Never.Task.WaitAsync(Token).ConfigureAwait(false);
    }

    /// <summary>Checks that the overlap lock of the tenant is free again.</summary>
    private static async Task<bool> IsFreeAsync(QueueManager queue)
    {
        var key = queue.Runtime.Isolate("schedule-overlap:report");
        if (!await queue.Runtime.Atomics.LockAsync(key, "test", TimeSpan.FromSeconds(10), Token).ConfigureAwait(false))
            return false;
        await queue.Runtime.Atomics.UnlockAsync(key, "test", Token).ConfigureAwait(false);
        return true;
    }

    private static void InterlockedMax(ref int target, int value)
    {
        for (var seen = Volatile.Read(ref target); value > seen; seen = Volatile.Read(ref target))
            Interlocked.CompareExchange(ref target, value, seen);
    }

    private static Task EventuallyAsync(Func<bool> condition) => EventuallyAsync(() => Task.FromResult(condition()));

    private static async Task EventuallyAsync(Func<Task<bool>> condition)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Token);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        while (!await condition().ConfigureAwait(false))
            await Task.Delay(20, limit.Token).ConfigureAwait(false);
    }

    private static async Task AssertItemsAsync(TenantQueue queue, string[] first, string[] second)
    {
        Assert.Equal(first, await queue.ItemsOfAsync("aa").ConfigureAwait(false));
        Assert.Equal(second, await queue.ItemsOfAsync("bb").ConfigureAwait(false));
    }
}
