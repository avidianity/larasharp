using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Locks;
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
            var atomics = new DelegatingAtomicStore(new MemoryAtomicStore(harness.Time)) { OnLock = key => Record(keys, key), OnGet = key => Record(keys, key) };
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
            var atomics = new DelegatingAtomicStore(new MemoryAtomicStore(harness.Time)) { OnLock = key => Record(keys, key) };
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
        Harness.RunAsync(Harness.Memory, harness => test(harness, new MemoryAtomicStore(harness.Time)));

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
