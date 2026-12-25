using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Operations;
using Npgsql;
using System.Net.Sockets;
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

    /// <summary>Nobody watches the worker, so no kind of a lost connection may end it.</summary>
    [DatabaseFact]
    public Task TheWorkerTriesAConnectionAgainThatClosedWhileItOpened() => CellApp.RunAsync(async app =>
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(CellApp.Token);
        var openings = new ClosedOpenings(2, isCentral: true);
        var control = new ControlApp(app, new DrainPart((_, _, _) => stop.CancelAsync()), openings);
        await control.AddAsync(Guid.CreateVersion7(), "cell.drain", """{"cell":"cell-a"}""", "pending").ConfigureAwait(false);

        var (code, output) = await control.RunAsync(stop.Token, "control:work").ConfigureAwait(false);

        Assert.Equal(CommandExitCodes.Success, code);
        Assert.Equal(0, openings.Left);
        Assert.Equal(2, output.Split("A PostgreSQL server does not answer").Length);
        Assert.Equal(["done"], await app.ExecuteAsync(Status).ConfigureAwait(false));
    });

    /// <summary>The rule for the end is the same as for every other error, and the operator learns the reason.</summary>
    [DatabaseTheory]
    [InlineData(false, "failed")]
    [InlineData(true, "broken")]
    public Task AnActionWithAConnectionThatClosedWhileItOpenedIsExplained(bool isAfterChange, string expected) => CellApp.RunAsync(async app =>
    {
        var control = new ControlApp(app, new DrainPart(async (_, run, token) =>
        {
            if (isAfterChange)
                await run.StepAsync("change", token).ConfigureAwait(false);
            throw new SocketException((int)SocketError.InvalidArgument);
        }));

        var (code, output) = await control.RunAsync("test:drain", "cell-a").ConfigureAwait(false);

        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains("A PostgreSQL server does not answer", output, StringComparison.Ordinal);
        Assert.DoesNotContain("SocketException", output, StringComparison.Ordinal);
        Assert.Equal([expected], await app.ExecuteAsync(Status).ConfigureAwait(false));
    });

    /// <summary>The driver reports a connection that ended between two queries as a wrong use of it, which would end the worker.</summary>
    [DatabaseFact]
    public Task AQueryAfterTheLossIsExplained() => CellApp.RunAsync(async app =>
    {
        var control = new ControlApp(app);
        await control.LockAsync(async session =>
        {
            await control.CutAsync().ConfigureAwait(false);
            await CellApp.WaitAsync(() => Task.FromResult(session.IsLost)).ConfigureAwait(false);

            var query = await Assert.ThrowsAsync<TenancyException>(() => new OperationTable(session.Sql).FindNextAsync(CellApp.Token)).ConfigureAwait(false);
            var transaction = await Assert.ThrowsAsync<TenancyException>(() =>
                session.TransactionAsync(() => Task.FromResult(true), CellApp.Token)).ConfigureAwait(false);

            Assert.Contains("lost its connection", query.Message, StringComparison.Ordinal);
            Assert.Equal(query.Message, transaction.Message);
        }).ConfigureAwait(false);
    });

    [DatabaseFact]
    public Task AStatementCanHaveItsOwnLimit() => CellApp.RunAsync(app => new ControlApp(app).LockAsync(async session =>
    {
        var blocker = await app.LockAsync("framework.operations").ConfigureAwait(false);
        await using (blocker.ConfigureAwait(false))
        {
            var startedAt = TimeProvider.System.GetTimestamp();
            await Assert.ThrowsAnyAsync<NpgsqlException>(() => new OperationTable(session.Sql.WithLimit(TimeSpan.FromSeconds(1))).FindNextAsync(CellApp.Token)).ConfigureAwait(false);
            Assert.InRange(TimeProvider.System.GetElapsedTime(startedAt), TimeSpan.Zero, TimeSpan.FromSeconds(8));

            var longer = new OperationTable(session.Sql.WithLimit(TimeSpan.FromMinutes(1))).FindNextAsync(CellApp.Token);
            await Task.Delay(TimeSpan.FromSeconds(12), CellApp.Token).ConfigureAwait(false);
            Assert.False(longer.IsCompleted);
            await blocker.CloseAsync().ConfigureAwait(false);
            Assert.Null(await longer.ConfigureAwait(false));
        }

        Assert.False(session.IsLost);
    }));

    /// <summary>The driver would refuse a longer one only when the statement runs, and would not name the reason.</summary>
    [DatabaseFact]
    public Task ALimitMustFitTheDriver() => CellApp.RunAsync(app => new ControlApp(app).LockAsync(async session =>
    {
        Assert.Null(await new OperationTable(session.Sql.WithLimit(EmbeddedSql.LongestLimit)).FindNextAsync(CellApp.Token).ConfigureAwait(false));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.Sql.WithLimit(TimeSpan.Zero));
        var error = Assert.Throws<ArgumentOutOfRangeException>(() => session.Sql.WithLimit(TimeSpan.MaxValue));
        Assert.Contains("less than or equal to '49.17:02:47'", error.Message, StringComparison.Ordinal);
    }));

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
