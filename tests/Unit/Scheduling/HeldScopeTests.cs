using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Scheduling;
using Larasharp.Framework.Scheduling.Contracts;
using Larasharp.Tests.Support.Queue;
using Larasharp.Tests.Support.Scheduling;
using Xunit;

namespace Larasharp.Tests.Unit.Scheduling;

/// <summary>A task that is due while its scope is held runs once after that, whichever installation then has the scope.</summary>
public sealed class HeldScopeTests
{
    private const string Later = "scope is held, so the task runs later";
    private const string Claimed = "another scheduler ran it";
    private readonly MemoryMissedTasks missed = new();
    private readonly List<string> ran = [];

    private static CancellationToken Token => Harness.Token;

    [Fact]
    public Task TaskThatWasMissedSeveralTimesRunsOnce() => WithTwoAsync(static task => task.Hourly(), async (source, target) =>
    {
        source.Scope.State = target.Scope.State = ScheduleScopeState.Held;
        for (var hour = 0; hour < 3; hour++)
        {
            Assert.Equal(Later, await source.RunAsync().ConfigureAwait(true));
            Assert.Equal(Claimed, await target.RunAsync().ConfigureAwait(true));
            Advance(TimeSpan.FromHours(1), source, target);
        }

        Advance(TimeSpan.FromMinutes(5), source, target);
        Assert.Empty(ran);
        target.Scope.State = ScheduleScopeState.Active;
        Assert.Equal("ran", await target.RunAsync().ConfigureAwait(true));
        Assert.Null(await target.RunAsync().ConfigureAwait(true));
        Assert.Equal(["target"], ran);
        Assert.Empty(missed.Stored);

        Advance(TimeSpan.FromMinutes(55), source, target);
        Assert.Equal("ran", await target.RunAsync().ConfigureAwait(true));
    });

    [Fact]
    public Task TickRunsOnceWhenTheScopeOpensInTheSameMinute() => WithTwoAsync(static task => task, async (source, target) =>
    {
        source.Scope.State = ScheduleScopeState.Held;
        Assert.Equal(Later, await source.RunAsync().ConfigureAwait(true));

        Assert.Equal("ran", await target.RunAsync().ConfigureAwait(true));

        source.Scope.State = ScheduleScopeState.Active;
        Assert.Equal(Claimed, await source.RunAsync().ConfigureAwait(true));
        Assert.Equal(["target"], ran);
    });

    [Fact]
    public Task TickThatAlreadyRanIsNotStored() => WithTwoAsync(static task => task, async (source, target) =>
    {
        Assert.Equal("ran", await source.RunAsync().ConfigureAwait(true));
        target.Scope.State = ScheduleScopeState.Held;

        Assert.Equal(Claimed, await target.RunAsync().ConfigureAwait(true));

        Assert.Empty(missed.Stored);
    });

    [Fact]
    public Task MissedTickAndDueTickAreOneRun() => WithTwoAsync(static task => task, async (source, target) =>
    {
        source.Scope.State = ScheduleScopeState.Held;
        await source.RunAsync().ConfigureAwait(true);
        Advance(TimeSpan.FromMinutes(1), source, target);
        source.Scope.State = ScheduleScopeState.Active;

        Assert.Equal("ran", await target.RunAsync().ConfigureAwait(true));
        Assert.Equal(Claimed, await source.RunAsync().ConfigureAwait(true));

        Assert.Equal(["target"], ran);
    });

    [Fact]
    public Task ScopeThatIsHeldAfterTheListStoresItsTask() => WithTwoAsync(static task => task, async (source, _) =>
    {
        source.Scope.StateAtStart = ScheduleScopeState.Held;
        Assert.Equal(Later, await source.RunAsync().ConfigureAwait(true));
        Assert.Single(missed.Stored);

        // The take happens inside the scope, so a refusal keeps the stored task.
        Advance(TimeSpan.FromMinutes(1), source);
        Assert.Equal(Later, await source.RunAsync().ConfigureAwait(true));
        Assert.Single(missed.Stored);
    });

    [Fact]
    public Task FailureToStoreATaskGivesTheTickBack() => WithTwoAsync(static task => task, async (source, target) =>
    {
        source.Scope.State = ScheduleScopeState.Held;
        missed.Failure = new TimeoutException("central database");
        Assert.Equal("dispatch failed", await source.RunAsync().ConfigureAwait(true));

        Assert.Equal("ran", await target.RunAsync().ConfigureAwait(true));
    });

    [Fact]
    public Task FiltersDecideWhenTheTaskIsDueAndWhenItRuns()
    {
        var allowed = false;
        return WithTwoAsync(task => task.Hourly().Between("01:00", "02:30").When(() => allowed), async (source, _) =>
        {
            source.Scope.State = ScheduleScopeState.Held;
            Assert.Equal("scope is held", await source.RunAsync().ConfigureAwait(true));
            Assert.Empty(missed.Stored);

            Advance(TimeSpan.FromHours(1), source);
            Assert.Equal(Later, await source.RunAsync().ConfigureAwait(true));
            source.Scope.State = ScheduleScopeState.Active;
            Advance(TimeSpan.FromMinutes(1), source);
            Assert.Equal("skipped by filter", await source.RunAsync().ConfigureAwait(true));

            source.Scope.State = ScheduleScopeState.Held;
            Advance(TimeSpan.FromMinutes(59), source);
            Assert.Equal(Later, await source.RunAsync().ConfigureAwait(true));
            allowed = true;
            source.Scope.State = ScheduleScopeState.Active;
            Advance(TimeSpan.FromMinutes(31), source);
            Assert.Equal("skipped by filter", await source.RunAsync().ConfigureAwait(true));
            Assert.Empty(ran);
        });
    }

    [Fact]
    public Task ManualRunOfAHeldScopeIsNotStored() => WithTwoAsync(static task => task, async (source, _) =>
    {
        source.Scope.State = ScheduleScopeState.Held;

        Assert.Equal("scope is held", Reason(await source.Scheduler.TestAsync("report", Token).ConfigureAwait(true)));

        Assert.Empty(missed.Stored);
    });

    [Fact]
    public Task TaskWithinAMinuteIsNotStored() => WithTwoAsync(static task => task.EveryThirtySeconds(), async (source, _) =>
    {
        source.Scope.State = ScheduleScopeState.Held;
        source.Harness.Time.Advance(TimeSpan.FromSeconds(30));

        Assert.Equal("scope is held", await source.RunAsync().ConfigureAwait(true));

        Assert.Empty(missed.Stored);
    });

    [Fact]
    public Task TasksWithTheSameNameAreStoredApart() => WithTwoAsync(static task => task, async (source, _) =>
    {
        source.Schedule.Call("report", _ => Task.CompletedTask).InEachScope();
        source.Scope.State = ScheduleScopeState.Held;

        await source.Scheduler.RunAsync(Token).ConfigureAwait(true);

        Assert.Equal(["report:0", "report:1"], missed.Stored.Select(static task => task.Task).Order(StringComparer.Ordinal));
    });

    [Fact]
    public Task WithoutAStoreAHeldScopeSkipsItsTasks() => WithTwoAsync(
        static task => task,
        async (source, _) =>
        {
            source.Scope.State = ScheduleScopeState.Held;
            Assert.Equal("scope is held", await source.RunAsync().ConfigureAwait(true));
            source.Scope.State = ScheduleScopeState.Active;
            Assert.Equal("ran", await source.RunAsync().ConfigureAwait(true));
        },
        hasStore: false);

    private static void Advance(TimeSpan time, params Installation[] installations)
    {
        foreach (var installation in installations)
            installation.Harness.Time.Advance(time);
    }

    private static string? Reason(IReadOnlyList<ScheduleRun>? runs) =>
        runs!.SingleOrDefault() is { } run ? run.Dispatched ? "ran" : run.Reason : null;

    /// <summary>Creates two installations with the same scope, the same task and shared stores.</summary>
    private Task WithTwoAsync(Func<ScheduledJob, ScheduledJob> configure, Func<Installation, Installation, Task> test, bool hasStore = true) =>
        Harness.RunAsync(Harness.Memory, first => Harness.RunAsync(Harness.Memory, second =>
        {
            var atomics = new MemoryAtomicStore(first.Time);
            return test(Create(first, "source"), Create(second, "target"));

            Installation Create(Harness harness, string name)
            {
                var installation = new Installation(harness, name, atomics, hasStore ? missed : null);
                configure(installation.Schedule.Call("report", _ =>
                {
                    ran.Add(name);
                    return Task.CompletedTask;
                })).InEachScope();
                return installation;
            }
        }));

    private sealed class Installation
    {
        internal Installation(Harness harness, string name, IAtomicStore atomics, MemoryMissedTasks? missed)
        {
            Harness = harness;
            var queue = harness.Manager(instance: name, atomics: atomics);
            Scheduler = new Scheduler(Schedule, queue);
            Scope = new OneScheduleScope(queue.Runtime.Services!);
            harness.Register(typeof(Scheduler), Scheduler);
            harness.Register(typeof(IScheduleScopes), Scope);
            harness.Register(typeof(IIsolationScope), Scope.Isolation);
            if (missed is not null)
                harness.Register(typeof(IMissedTasks), missed);
        }

        internal Harness Harness { get; }

        internal Schedule Schedule { get; } = new();

        internal Scheduler Scheduler { get; }

        internal OneScheduleScope Scope { get; }

        internal async Task<string?> RunAsync() => Reason(await Scheduler.RunAsync(Token).ConfigureAwait(false));
    }
}
