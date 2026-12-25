using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Scheduling;
using Larasharp.Framework.Scheduling.Contracts;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Support.Scheduling;

/// <summary>One installation of an application, with its own scheduler and its own view of one isolation scope.</summary>
internal sealed class ScheduleInstallation
{
    internal ScheduleInstallation(Harness harness, string name, IAtomicStore atomics, MemoryMissedTasks? missed, IQueueDriver? driver = null)
    {
        Harness = harness;
        var queue = harness.Manager(driver, instance: name, atomics: atomics);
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

    /// <summary>Gets "ran", the reason why the only task did not run, or null when no task was due.</summary>
    internal static string? Reason(IReadOnlyList<ScheduleRun>? runs) =>
        runs!.SingleOrDefault() is { } run ? run.Dispatched ? "ran" : run.Reason : null;

    internal async Task<string?> RunAsync(CancellationToken? stop = null) =>
        Reason(await Scheduler.RunAsync(stop ?? Harness.Token).ConfigureAwait(false));

    /// <summary>Stores the task of the held scope, and opens the scope after <paramref name="delay"/>.</summary>
    internal async Task MissAsync(TimeSpan delay)
    {
        Scope.State = ScheduleScopeState.Held;
        Assert.Equal("scope is held, so the task runs later", await RunAsync().ConfigureAwait(false));
        Harness.Time.Advance(delay);
        Scope.State = ScheduleScopeState.Active;
    }
}
