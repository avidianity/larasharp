using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Scheduling;
using Larasharp.Tests.Support.Queue;
using Larasharp.Tests.Support.Scheduling;
using Xunit;

namespace Larasharp.Tests.Unit.Scheduling;

/// <summary>A missed task stays stored until it starts, and it never starts twice.</summary>
public sealed class MissedTaskRecoveryTests
{
    private readonly MemoryMissedTasks missed = new();
    private int ran;

    private static CancellationToken Token => Harness.Token;

    /// <summary>The stop arrives while the task is taken, in a filter, or in a hook before the task.</summary>
    [Theory]
    [InlineData("take", false)]
    [InlineData("filter", false)]
    [InlineData("filter", true)]
    [InlineData("hook", false)]
    [InlineData("hook", true)]
    public Task StopBeforeTheTaskStartsKeepsIt(string moment, bool isSameMinute) => RunAsync(async (harness, atomics) =>
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var isStopping = true;
        var installation = new ScheduleInstallation(harness, "cell-a", atomics, missed);
        installation.Schedule.Call("report", _ => Task.FromResult(ran++)).Hourly().InEachScope()
            .When(async (_, _) =>
            {
                await StopAsync("filter").ConfigureAwait(false);
                return true;
            })
            .Before((_, _) => StopAsync("hook"));
        await MissAsync(installation, isSameMinute ? TimeSpan.Zero : TimeSpan.FromMinutes(1)).ConfigureAwait(true);
        missed.OnChanged = moment == "take" ? stop.Cancel : null;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => installation.RunAsync(stop.Token)).ConfigureAwait(true);
        Assert.Equal(0, ran);
        Assert.Single(missed.Stored);

        isStopping = false;
        missed.OnChanged = null;
        Assert.Equal("ran", await installation.RunAsync().ConfigureAwait(true));
        Assert.Empty(missed.Stored);
        harness.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Null(await installation.RunAsync().ConfigureAwait(true));
        Assert.Equal(1, ran);

        Task StopAsync(string current) => isStopping && current == moment ? stop.CancelAsync() : Task.CompletedTask;
    });

    [Fact]
    public Task MaintenanceModeKeepsTheTask() => RunAsync(async (harness, atomics) =>
    {
        using var cache = new ArrayCache(harness.Time);
        var mode = new CacheMaintenanceMode(cache, "demo:production", harness.Time.Now, harness.Time);
        harness.Register(typeof(IMaintenanceMode), mode);
        var installation = Create(harness, atomics);
        await MissAsync(installation, TimeSpan.FromMinutes(1)).ConfigureAwait(true);
        await mode.ActivateAsync(new MaintenancePayload(Message: "Down"), Token).ConfigureAwait(true);

        Assert.Equal("application is in maintenance mode", await installation.RunAsync().ConfigureAwait(true));
        Assert.Single(missed.Stored);

        await mode.DeactivateAsync(Token).ConfigureAwait(true);
        harness.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal("ran", await installation.RunAsync().ConfigureAwait(true));
        Assert.Empty(missed.Stored);
        Assert.Equal(1, ran);
    });

    [Fact]
    public Task DispatchThatFailsBeforeThePushKeepsTheTask() => RunAsync(async (harness, atomics) =>
    {
        var isDown = false;
        var failing = new DelegatingAtomicStore(atomics) { OnLock = _ => isDown ? throw new IOException("atomic store") : Task.CompletedTask };
        var installation = new ScheduleInstallation(harness, "cell-a", failing, missed, new FakeQueueDriver());
        installation.Schedule.Job(() => new RecordJob { Name = "report" }).Hourly().InEachScope();
        await MissAsync(installation, TimeSpan.FromMinutes(1)).ConfigureAwait(true);
        isDown = true;

        Assert.Equal("dispatch failed", await installation.RunAsync().ConfigureAwait(true));
        Assert.Single(missed.Stored);

        isDown = false;
        Assert.Equal("ran", await installation.RunAsync().ConfigureAwait(true));
        Assert.Empty(missed.Stored);
    });

    /// <summary>A push that fails can still have stored the job, so the task is not tried again.</summary>
    [Fact]
    public Task PushThatFailsIsNotRepeated() => RunAsync(async (harness, atomics) =>
    {
        var pushes = 0;
        var driver = new FakeQueueDriver { OnPush = _ => ++pushes > 0 ? throw new IOException("connection lost") : Task.CompletedTask };
        var installation = new ScheduleInstallation(harness, "cell-a", atomics, missed, driver);
        installation.Schedule.Job(() => new RecordJob { Name = "report" }).Hourly().InEachScope();
        await MissAsync(installation, TimeSpan.FromMinutes(1)).ConfigureAwait(true);

        Assert.Equal("dispatch failed", await installation.RunAsync().ConfigureAwait(true));

        Assert.Empty(missed.Stored);
        Assert.Null(await installation.RunAsync().ConfigureAwait(true));
        Assert.Equal(1, pushes);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task TaskThatStartedIsNotRepeated(bool isStopped) => RunAsync(async (harness, atomics) =>
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var installation = new ScheduleInstallation(harness, "cell-a", atomics, missed);
        installation.Schedule.Call("report", async token =>
        {
            ran++;
            if (isStopped)
                await stop.CancelAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException("broken");
        }).Hourly().InEachScope();
        await MissAsync(installation, TimeSpan.FromMinutes(1)).ConfigureAwait(true);

        if (isStopped)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => installation.RunAsync(stop.Token)).ConfigureAwait(true);
        else
            Assert.Equal("dispatch failed", await installation.RunAsync().ConfigureAwait(true));

        Assert.Empty(missed.Stored);
        Assert.Null(await installation.RunAsync().ConfigureAwait(true));
        Assert.Equal(1, ran);
    });

    /// <summary>The store keeps the task, and the client then sees the stop instead of the answer.</summary>
    [Fact]
    public Task StopWhileTheTaskIsStoredKeepsTheClaimOfItsTick() => RunAsync(async (harness, atomics) =>
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var released = 0;
        var watched = new DelegatingAtomicStore(atomics) { OnUnlock = _ => Task.FromResult(released++) };
        var installation = Create(harness, watched);
        installation.Scope.State = ScheduleScopeState.Held;
        missed.OnChanged = stop.Cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => installation.RunAsync(stop.Token)).ConfigureAwait(true);
        missed.OnChanged = null;
        Assert.Single(missed.Stored);
        Assert.Equal(0, released);

        installation.Scope.State = ScheduleScopeState.Active;
        Assert.Equal("ran", await installation.RunAsync().ConfigureAwait(true));
        harness.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Null(await installation.RunAsync().ConfigureAwait(true));
        Assert.Equal(1, ran);
    });

    private static Task RunAsync(Func<Harness, MemoryAtomicStore, Task> test) =>
        Harness.RunAsync(Harness.Memory, harness => test(harness, new MemoryAtomicStore(harness.Time)));

    /// <summary>Stores the task of a held scope, and opens the scope after <paramref name="delay"/>.</summary>
    private static async Task MissAsync(ScheduleInstallation installation, TimeSpan delay)
    {
        installation.Scope.State = ScheduleScopeState.Held;
        Assert.Equal("scope is held, so the task runs later", await installation.RunAsync().ConfigureAwait(false));
        installation.Harness.Time.Advance(delay);
        installation.Scope.State = ScheduleScopeState.Active;
    }

    private ScheduleInstallation Create(Harness harness, IAtomicStore atomics)
    {
        var installation = new ScheduleInstallation(harness, "cell-a", atomics, missed);
        installation.Schedule.Call("report", _ => Task.FromResult(ran++)).Hourly().InEachScope();
        return installation;
    }
}
