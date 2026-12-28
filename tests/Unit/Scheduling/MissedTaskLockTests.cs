using Larasharp.Framework.Testing;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Tests.Support.Queue;
using Larasharp.Tests.Support.Scheduling;
using Xunit;

namespace Larasharp.Tests.Unit.Scheduling;

/// <summary>A lock that fails before a missed task starts does not lose the task.</summary>
public sealed class MissedTaskLockTests
{
    private readonly MemoryMissedTasks missed = new();

    [Theory]
    [InlineData("main")]
    [InlineData("sync")]
    public Task FailureOfTheUniqueLockKeepsTheTask(string connection) => RunAsync(async (harness, atomics) =>
    {
        var isDown = true;
        var failing = new DelegatingAtomicStore(atomics)
        {
            OnLock = key => isDown && IsUnique(key) ? throw new IOException("atomic store") : Task.CompletedTask,
        };
        var installation = await MissUniqueJobAsync(harness, failing, connection).ConfigureAwait(true);

        Assert.Equal("dispatch failed", await installation.RunAsync().ConfigureAwait(true));
        Assert.Single(missed.Stored);

        isDown = false;
        Assert.Equal("ran", await installation.RunAsync().ConfigureAwait(true));
        Assert.Empty(missed.Stored);
    });

    /// <summary>The store takes the unique lock, and the client then sees the stop instead of the answer.</summary>
    [Theory]
    [InlineData("main")]
    [InlineData("sync")]
    public Task StopDuringTheUniqueLockKeepsTheTask(string connection) => RunAsync(async (harness, atomics) =>
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Harness.Token);
        var stopping = new DelegatingAtomicStore(atomics) { OnLocked = key => IsUnique(key) ? stop.CancelAsync() : Task.CompletedTask };
        var installation = await MissUniqueJobAsync(harness, stopping, connection).ConfigureAwait(true);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => installation.RunAsync(stop.Token)).ConfigureAwait(true);
        Assert.Single(missed.Stored);
        Assert.Empty(harness.Journal.Entries);

        Assert.Equal("ran", await installation.RunAsync().ConfigureAwait(true));
        Assert.Empty(missed.Stored);
    });

    /// <summary>The attempt that puts the task back cannot release its locks, so the next attempt takes them over.</summary>
    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    public Task LocksOfAFailedAttemptDoNotStopTheNextOne(bool isJob, int minutesLater) => RunAsync(async (harness, atomics) =>
    {
        var isDown = true;
        var failing = new DelegatingAtomicStore(atomics) { OnUnlock = _ => FailAsync("atomic store") };
        var installation = new ScheduleInstallation(harness, "cell-a", failing, missed, new FakeQueueDriver());
        var ran = 0;
        var task = isJob
            ? installation.Schedule.Job(() => new RecordJob { Name = "report" })
            : installation.Schedule.Call("report", _ => Task.FromResult(ran++));
        task.Hourly().InEachScope().WithoutOverlapping().Before((_, _) => FailAsync("hook"));
        await installation.MissAsync(TimeSpan.FromMinutes(1)).ConfigureAwait(true);

        Assert.Equal("dispatch failed", await installation.RunAsync().ConfigureAwait(true));
        Assert.Single(missed.Stored);

        isDown = false;
        harness.Time.Advance(TimeSpan.FromMinutes(minutesLater));
        Assert.Equal("ran", await installation.RunAsync().ConfigureAwait(true));
        Assert.Empty(missed.Stored);
        Assert.Equal(isJob ? 0 : 1, ran);

        Task FailAsync(string message) => isDown ? throw new IOException(message) : Task.CompletedTask;
    });

    /// <summary>A missed task takes over only locks of its own attempts.</summary>
    [Fact]
    public Task LockOfAnotherRunStopsTheTask() => RunAsync(async (harness, atomics) =>
    {
        var installation = new ScheduleInstallation(harness, "cell-a", atomics, missed, new FakeQueueDriver());
        installation.Schedule.Job(() => new RecordJob { Name = "report" }).Hourly().InEachScope().WithoutOverlapping();
        Assert.Equal("ran", await installation.RunAsync().ConfigureAwait(true));
        harness.Time.Advance(TimeSpan.FromHours(1));
        await installation.MissAsync(TimeSpan.FromMinutes(1)).ConfigureAwait(true);

        Assert.Equal("previous run still going", await installation.RunAsync().ConfigureAwait(true));
        Assert.Empty(missed.Stored);
    });

    private static bool IsUnique(string key) => key.Contains("unique:", StringComparison.Ordinal);

    private static Task RunAsync(Func<Harness, SharedAtomicStoreFake, Task> test) =>
        Harness.RunAsync(Harness.Memory, harness => test(harness, new SharedAtomicStoreFake(harness.Time)));

    private async Task<ScheduleInstallation> MissUniqueJobAsync(Harness harness, DelegatingAtomicStore atomics, string connection)
    {
        harness.Register(typeof(IJobIsolation), new AdmittedJobs());
        var installation = new ScheduleInstallation(harness, "cell-a", atomics, missed, new FakeQueueDriver());
        installation.Schedule.Job(() => new UniqueJob { Key = "report" }, new DispatchOptions { Connection = connection }).Hourly().InEachScope();
        await installation.MissAsync(TimeSpan.FromMinutes(1)).ConfigureAwait(false);
        return installation;
    }
}
