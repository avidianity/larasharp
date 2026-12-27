using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Scheduling;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Unit.Scheduling;

/// <summary>During a deploy, the schedulers of two releases of one instance run at the same time.</summary>
public sealed class ScheduleInstanceTests
{
    private static CancellationToken Token => Harness.Token;

    [Fact]
    public Task TwoSchedulersOfOneInstanceRunEachTaskOnce() => RunAsync(async (harness, atomics) =>
    {
        var ran = new List<string>();
        Scheduler Create(string instance) => new(Tasks(ran), harness.Manager(instance: instance, atomics: atomics));

        var first = await Create("cell-a").RunAsync(Token).ConfigureAwait(true);
        var second = await Create("cell-a").RunAsync(Token).ConfigureAwait(true);

        Assert.All(first, run => Assert.True(run.Dispatched));
        Assert.All(second, run => Assert.Equal("another scheduler ran it", run.Reason));
        Assert.Equal(["same-1", "same-2", "other"], ran);

        await Create("cell-b").RunAsync(Token).ConfigureAwait(true);
        Assert.Equal(6, ran.Count);
        harness.Time.Advance(TimeSpan.FromMinutes(1));
        await Create("cell-a").RunAsync(Token).ConfigureAwait(true);
        Assert.Equal(9, ran.Count);
    });

    [Fact]
    public Task TheNextSchedulerRunsWhatAStoppedSchedulerLeft() => RunAsync(async (harness, atomics) =>
    {
        var ran = new List<string>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var schedule = Tasks(ran, onFirst: stop.Cancel);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new Scheduler(schedule, harness.Manager(instance: "cell-a", atomics: atomics)).RunAsync(stop.Token)).ConfigureAwait(true);
        Assert.Equal(["same-1"], ran);

        await new Scheduler(Tasks(ran), harness.Manager(instance: "cell-a", atomics: atomics)).RunAsync(Token).ConfigureAwait(true);

        Assert.Equal(["same-1", "same-2", "other"], ran);
    });

    [Fact]
    public Task StopInABeforeHookLeavesTheTaskToTheNextScheduler() => RunAsync(async (harness, atomics) =>
    {
        var ran = 0;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        Scheduler Create(Func<Task> before)
        {
            var schedule = new Schedule();
            schedule.Call("report", _ => Task.FromResult(ran++)).Before((_, _) => before());
            return new Scheduler(schedule, harness.Manager(instance: "cell-a", atomics: atomics));
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Create(stop.CancelAsync).RunAsync(stop.Token)).ConfigureAwait(true);
        Assert.Equal(0, ran);

        Assert.True(Assert.Single(await Create(() => Task.CompletedTask).RunAsync(Token).ConfigureAwait(true)).Dispatched);
        Assert.Equal(1, ran);
    });

    [Fact]
    public Task StopInABeforeHookPushesNoJob() => RunAsync(async (harness, atomics) =>
    {
        var pushes = 0;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var schedule = new Schedule();
        schedule.Job(() => new RecordJob { Name = "report" }).Before((_, _) => stop.CancelAsync());
        var driver = new FakeQueueDriver { OnPush = _ => Task.FromResult(pushes++) };
        var scheduler = new Scheduler(schedule, harness.Manager(driver, instance: "cell-a", atomics: atomics));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scheduler.RunAsync(stop.Token)).ConfigureAwait(true);
        Assert.Equal(0, pushes);

        await scheduler.RunAsync(Token).ConfigureAwait(true);
        Assert.Equal(1, pushes);
    });

    [Fact]
    public Task FailureOfABeforeHookLeavesTheTaskToAnotherServer() => RunAsync(async (harness, atomics) =>
    {
        var ran = 0;
        var hooks = 0;
        var schedule = new Schedule();
        schedule.Call("report", _ => Task.FromResult(ran++)).OnOneServer()
            .Before((_, _) => hooks++ == 0 ? throw new IOException("hook") : Task.CompletedTask);
        Task<IReadOnlyList<ScheduleRun>> RunServerAsync() => new Scheduler(schedule, harness.Manager(atomics: atomics)).RunAsync(Token);

        Assert.Equal("dispatch failed", Assert.Single(await RunServerAsync().ConfigureAwait(true)).Reason);
        Assert.True(Assert.Single(await RunServerAsync().ConfigureAwait(true)).Dispatched);
        Assert.Equal("another scheduler ran it", Assert.Single(await RunServerAsync().ConfigureAwait(true)).Reason);
        Assert.Equal(1, ran);
    });

    /// <summary>The store takes the claim, and the client then sees the stop instead of the answer.</summary>
    [Fact]
    public Task StopDuringTheClaimGivesTheClaimBack() => RunAsync(async (harness, atomics) =>
    {
        var ran = new List<string>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var stopping = new DelegatingAtomicStore(atomics) { OnLocked = _ => stop.CancelAsync() };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new Scheduler(Tasks(ran), harness.Manager(instance: "cell-a", atomics: stopping)).RunAsync(stop.Token)).ConfigureAwait(true);
        Assert.Empty(ran);

        await new Scheduler(Tasks(ran), harness.Manager(instance: "cell-a", atomics: atomics)).RunAsync(Token).ConfigureAwait(true);
        Assert.Equal(["same-1", "same-2", "other"], ran);
    });

    [Fact]
    public Task StopDuringThePushDispatchesTheJobOnce() => RunAsync(async (harness, atomics) =>
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var driver = new FakeQueueDriver { OnPush = _ => stop.CancelAsync() };
        var schedule = new Schedule();
        schedule.Job(() => new RecordJob { Name = "report" });
        var queue = harness.Manager(driver, instance: "cell-a", atomics: atomics);

        Assert.True(Assert.Single(await new Scheduler(schedule, queue).RunAsync(stop.Token).ConfigureAwait(true)).Dispatched);
        Assert.False(Assert.Single(await new Scheduler(schedule, queue).RunAsync(Token).ConfigureAwait(true)).Dispatched);

        Assert.Equal(1, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
    });

    /// <summary>The sync connection runs the job inside the push, so the job must still see the stop.</summary>
    [Fact]
    public Task StopReachesAJobThatRunsInsideThePush() => RunAsync(async (harness, atomics) =>
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var schedule = new Schedule();
        schedule.Job(() => new SlowJob(), new DispatchOptions { Connection = "sync" });
        var running = new Scheduler(schedule, harness.Manager(instance: "cell-a", atomics: atomics)).RunAsync(stop.Token);
        await harness.Journal.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), Token).ConfigureAwait(true);

        await stop.CancelAsync().ConfigureAwait(true);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(TimeSpan.FromSeconds(10), Token)).ConfigureAwait(true);
    });

    [Fact]
    public Task ATaskOnOneServerRunsOnceInAllInstances() => RunAsync(async (harness, atomics) =>
    {
        var ran = 0;
        var schedule = new Schedule();
        schedule.Call("report", _ => Task.FromResult(ran++)).OnOneServer();

        await new Scheduler(schedule, harness.Manager(instance: "cell-a", atomics: atomics)).RunAsync(Token).ConfigureAwait(true);
        await new Scheduler(schedule, harness.Manager(instance: "cell-b", atomics: atomics)).RunAsync(Token).ConfigureAwait(true);

        Assert.Equal(1, ran);
    });

    [Fact]
    public Task OverlapOfAnInstanceTaskDoesNotBlockAnotherInstance() => RunAsync(async (harness, atomics) =>
    {
        var ran = new List<string>();
        Scheduler Create(string instance, Func<Task>? during = null)
        {
            var schedule = new Schedule();
            schedule.Call("cleanup", async _ =>
            {
                ran.Add(instance);
                if (during is not null)
                    await during().ConfigureAwait(true);
            }).WithoutOverlapping();
            return new Scheduler(schedule, harness.Manager(instance: instance, atomics: atomics));
        }

        await Create("cell-a", async () =>
        {
            await Create("cell-b").RunAsync(Token).ConfigureAwait(true);
            harness.Time.Advance(TimeSpan.FromMinutes(1));
            var blocked = Assert.Single(await Create("cell-a").RunAsync(Token).ConfigureAwait(true));
            Assert.Equal("previous run still going", blocked.Reason);
        }).RunAsync(Token).ConfigureAwait(true);

        Assert.Equal(["cell-a", "cell-b"], ran);
    });

    [Fact]
    public Task AManualRunNeedsNoClaim() => RunAsync(async (harness, atomics) =>
    {
        var ran = new List<string>();
        var scheduler = new Scheduler(Tasks(ran), harness.Manager(instance: "cell-a", atomics: atomics));

        await scheduler.TestAsync("other", Token).ConfigureAwait(true);
        await scheduler.TestAsync("other", Token).ConfigureAwait(true);

        Assert.Equal(["other", "other"], ran);
    });

    [Fact]
    public async Task WithoutAnInstanceTheSchedulerClaimsNothing()
    {
        await Harness.RunAsync(Harness.Memory, async harness =>
        {
            var keys = new List<string>();
            var atomics = new DelegatingAtomicStore(MemoryAtomicStore.ForTests(harness.Time)) { OnLock = key => Record(keys, key), OnGet = key => Record(keys, key) };
            var ran = new List<string>();

            await new Scheduler(Tasks(ran), harness.Manager(atomics: atomics)).RunAsync(Token).ConfigureAwait(true);

            Assert.Equal(3, ran.Count);
            Assert.Empty(keys);
        });
    }

    [Fact]
    public async Task WithoutAnInstanceOverlapAndServerLocksKeepTheirNames()
    {
        await Harness.RunAsync(Harness.Memory, async harness =>
        {
            var keys = new List<string>();
            var atomics = new DelegatingAtomicStore(MemoryAtomicStore.ForTests(harness.Time)) { OnLock = key => Record(keys, key) };
            var schedule = new Schedule();
            schedule.Call("report", _ => Task.CompletedTask).OnOneServer().WithoutOverlapping();

            await new Scheduler(schedule, harness.Manager(atomics: atomics)).RunAsync(Token).ConfigureAwait(true);

            Assert.Equal(["schedule:report:202612200000", "schedule-overlap:report"], keys);
        });
    }

    private static Task Record(List<string> keys, string key)
    {
        keys.Add(key);
        return Task.CompletedTask;
    }

    private static Task RunAsync(Func<Harness, IAtomicStore, Task> test) =>
        Harness.RunAsync(Harness.Memory, harness => test(harness, MemoryAtomicStore.ForTests(harness.Time)));

    /// <summary>Two tasks share a name, which a schedule allows.</summary>
    private static Schedule Tasks(List<string> ran, Action? onFirst = null)
    {
        var schedule = new Schedule();
        schedule.Call("same", _ =>
        {
            ran.Add("same-1");
            onFirst?.Invoke();
            return Task.CompletedTask;
        });
        schedule.Call("same", _ =>
        {
            ran.Add("same-2");
            return Task.CompletedTask;
        });
        schedule.Call("other", _ =>
        {
            ran.Add("other");
            return Task.CompletedTask;
        });
        return schedule;
    }
}
