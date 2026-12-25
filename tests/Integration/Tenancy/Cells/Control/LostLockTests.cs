using Larasharp.Framework.Console;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control;

/// <summary>The lock belongs to a connection, so a process without this connection must stop its work.</summary>
public sealed class LostLockTests
{
    private const string Status = "select status from framework.operations";

    [DatabaseFact]
    public Task WorkOutsideTheDatabaseStopsWhenTheLockIsLost() => CellApp.RunAsync(app => StopsAsync(app, static control => control.CutAsync(), TimeSpan.FromSeconds(8)));

    /// <summary>The server keeps the lock of a silent client for 30 seconds, so the process must stop earlier.</summary>
    [DatabaseFact]
    public Task WorkStopsWhenTheNetworkIsSilent() => CellApp.RunAsync(async app =>
    {
        var proxy = StallingProxy.For(app);
        await using var lifetime = proxy.ConfigureAwait(false);
        await StopsAsync(app, _ => proxy.StallAsync(), TimeSpan.FromSeconds(25)).ConfigureAwait(false);
    });

    [DatabaseFact]
    public Task AnActionThatEndsWithoutTheLockIsNotFinished() => CellApp.RunAsync(async app =>
    {
        ControlApp? control = null;
        control = new ControlApp(app, new DrainPart((_, _, _) => control!.CutAsync()));
        await AssertLostAsync(app, control).ConfigureAwait(false);
    });

    [DatabaseFact]
    public Task AnActionThatFailsWithoutTheLockIsNotFinished() => CellApp.RunAsync(async app =>
    {
        ControlApp? control = null;
        control = new ControlApp(app, new DrainPart(async (_, run, _) =>
        {
            await control!.CutAsync().ConfigureAwait(false);
            await CellApp.WaitAsync(() => Task.FromResult(run.Session.IsLost)).ConfigureAwait(false);
            throw new InvalidOperationException("topsecret");
        }));
        await AssertLostAsync(app, control).ConfigureAwait(false);
    });

    [DatabaseFact]
    public Task TheWorkerGoesOnAfterItLostItsConnection() => CellApp.RunAsync(async app =>
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(CellApp.Token);
        var runs = 0;
        ControlApp? control = null;
        control = new ControlApp(app, new DrainPart((_, _, _) => ++runs < 3 ? control!.CutAsync() : stop.CancelAsync()));
        await control.AddAsync(Guid.CreateVersion7(), "cell.drain", """{"cell":"cell-a"}""", "pending").ConfigureAwait(false);

        var (code, output) = await control.RunAsync(stop.Token, "control:work").ConfigureAwait(false);

        Assert.Equal(CommandExitCodes.Success, code);
        Assert.Equal(3, runs);
        Assert.Equal(2, output.Split("lost its connection").Length);
        Assert.Equal(["done"], await app.ExecuteAsync(Status).ConfigureAwait(false));
    });

    private static async Task StopsAsync(CellApp app, Func<ControlApp, Task> cut, TimeSpan limit)
    {
        var elapsed = TimeSpan.MaxValue;
        ControlApp? control = null;
        control = new ControlApp(app, new DrainPart(async (_, _, token) =>
        {
            await cut(control!).ConfigureAwait(false);
            var startedAt = TimeProvider.System.GetTimestamp();
            await Task.Delay(TimeSpan.FromMinutes(1), token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            elapsed = TimeProvider.System.GetElapsedTime(startedAt);
            token.ThrowIfCancellationRequested();
        }));
        await AssertLostAsync(app, control).ConfigureAwait(false);
        Assert.InRange(elapsed, TimeSpan.Zero, limit);
    }

    private static async Task AssertLostAsync(CellApp app, ControlApp control)
    {
        var (code, output) = await control.RunAsync("test:drain", "cell-a").ConfigureAwait(false);

        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains("lost its connection", output, StringComparison.Ordinal);
        Assert.DoesNotContain("topsecret", output, StringComparison.Ordinal);
        Assert.Equal(["running"], await app.ExecuteAsync(Status).ConfigureAwait(false));
    }
}
