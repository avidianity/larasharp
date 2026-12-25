using Larasharp.Framework.Console;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Operations;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control;

/// <summary>An operation that can have left a tenant closed stops every other one, until it is continued or undone.</summary>
public sealed class BlockTests
{
    private const string Status = "select status from framework.operations order by id";
    private const string Input = """{"cell":"old"}""";
    private const string OwnerIs = "select operation from held";
    private static readonly Guid Old = Guid.CreateVersion7();

    /// <summary>An older tool must not end what it does not understand, because the tenant would stay closed.</summary>
    [DatabaseTheory]
    [InlineData("tenant.move", "{}", "operation:cancel", "does not know the action tenant.move")]
    [InlineData("tenant.move", "{}", "operation:retry", "does not know the action tenant.move")]
    [InlineData("cell.drain", """{"cell":"old","more":1}""", "operation:cancel", "The input of cell.drain is not valid")]
    [InlineData("cell.drain", """{"cell":"old","more":1}""", "operation:retry", "The input of cell.drain is not valid")]
    public Task AToolThatDoesNotUnderstandAnOperationKeepsTheBlock(string action, string input, string command, string expected) => CellApp.RunAsync(async app =>
    {
        var control = new ControlApp(app, new DrainPart(static (_, _, _) => Task.CompletedTask));
        await control.AddAsync(Old, action, input, "running").ConfigureAwait(false);

        var (code, output) = await control.RunAsync(command, Old.ToString()).ConfigureAwait(false);

        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains(expected, output, StringComparison.Ordinal);
        Assert.Contains($"'{command} {Old}'", output, StringComparison.Ordinal);
        Assert.Equal(["running null"], await app.ExecuteAsync("select status, started_at from framework.operations").ConfigureAwait(false));

        Assert.Contains($"'{command} {Old}'", await WorkAsync(control, "Operation").ConfigureAwait(false), StringComparison.Ordinal);
        Assert.Equal(CommandExitCodes.Failure, (await control.RunAsync("test:drain", "new").ConfigureAwait(false)).Code);
        Assert.Equal(["running", "failed"], await app.ExecuteAsync(Status).ConfigureAwait(false));
    });

    [DatabaseTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AnUnexpectedFailureKeepsTheBlockUntilTheOperatorDecides(bool isUndo) => CellApp.RunAsync(async app =>
    {
        Exception? failure = new InvalidOperationException("topsecret");
        Task Work() => failure is null ? Task.CompletedTask : throw failure;
        var control = new ControlApp(app, new DrainPart((_, _, _) => Work(), _ => Work()));
        await control.AddAsync(Old, "cell.drain", Input, "running").ConfigureAwait(false);

        Assert.Equal(CommandExitCodes.Failure, (await control.RunAsync(isUndo ? "operation:cancel" : "operation:retry", Old.ToString()).ConfigureAwait(false)).Code);
        failure = null;
        var (code, output) = await control.RunAsync("test:drain", "new").ConfigureAwait(false);

        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains($"'operation:retry {Old}'", output, StringComparison.Ordinal);
        Assert.Contains($"'operation:cancel {Old}'", output, StringComparison.Ordinal);
        Assert.Equal(["broken", "failed"], await app.ExecuteAsync(Status).ConfigureAwait(false));

        Assert.Equal(CommandExitCodes.Success, (await control.RunAsync(isUndo ? "operation:retry" : "operation:cancel", Old.ToString()).ConfigureAwait(false)).Code);
        Assert.Equal(CommandExitCodes.Success, (await control.RunAsync("test:drain", "new").ConfigureAwait(false)).Code);
        Assert.Equal([isUndo ? "done" : "cancelled", "done"], await app.ExecuteAsync(Status).ConfigureAwait(false));
    });

    /// <summary>Nobody watches the worker, so it must neither repeat the broken operation nor fail the ones that wait.</summary>
    [DatabaseFact]
    public Task TheWorkerWaitsBehindABrokenOperation() => CellApp.RunAsync(async app =>
    {
        List<string> work = [];
        var control = new ControlApp(app, new DrainPart(async (cell, run, token) =>
        {
            await run.StepAsync("change", token).ConfigureAwait(false);
            work.Add(cell);
            if (cell == "old")
                throw new InvalidOperationException("topsecret");
        }));
        await control.AddAsync(Old, "cell.drain", Input, "pending").ConfigureAwait(false);
        await control.AddAsync(Guid.CreateVersion7(), "cell.drain", """{"cell":"new"}""", "pending").ConfigureAwait(false);

        var output = await WorkAsync(control, "operation:cancel").ConfigureAwait(false);

        Assert.Contains($"'operation:retry {Old}'", output, StringComparison.Ordinal);
        Assert.Equal(["old"], work);
        Assert.Equal(["broken", "pending"], await app.ExecuteAsync(Status).ConfigureAwait(false));
    });

    /// <summary>The second operation owns the tenant now, so the old one must not open it.</summary>
    [DatabaseTheory]
    [InlineData(true)]
    [InlineData(false)]
    public Task AnOldOperationLeavesNewerWorkAlone(bool isUndoneBefore) => CellApp.RunAsync(async app =>
    {
        var undone = 0;
        var control = new ControlApp(app, new DrainPart(
            async (cell, run, _) =>
            {
                await app.ExecuteAsync($"update held set operation = '{run.Id}'").ConfigureAwait(false);
                if (cell == "old")
                    throw new TenancyException("The disk is full.");
            },
            async run =>
            {
                undone++;
                await app.ExecuteAsync($"update held set operation = null where operation = '{run.Id}'").ConfigureAwait(false);
            }));
        await app.ExecuteAsync("create table held (operation uuid); insert into held values (null)").ConfigureAwait(false);
        await control.RunAsync("test:drain", "old").ConfigureAwait(false);
        var old = (await app.ExecuteAsync(OwnerIs).ConfigureAwait(false)).Single();
        if (isUndoneBefore)
            Assert.Equal(CommandExitCodes.Success, (await control.RunAsync("operation:cancel", old).ConfigureAwait(false)).Code);
        await control.RunAsync("test:drain", "new").ConfigureAwait(false);
        var newer = await app.ExecuteAsync(OwnerIs).ConfigureAwait(false);
        var before = await app.ExecuteAsync("select finished_at::text, cancel_requested_at::text from framework.operations order by id").ConfigureAwait(false);

        var (code, output) = await control.RunAsync("operation:cancel", old).ConfigureAwait(false);

        Assert.Equal(CommandExitCodes.Success, code);
        Assert.Contains("is cancelled", output, StringComparison.Ordinal);
        Assert.Equal(1, undone);
        Assert.Equal(newer, await app.ExecuteAsync(OwnerIs).ConfigureAwait(false));
        Assert.Equal(["cancelled", "done"], await app.ExecuteAsync(Status).ConfigureAwait(false));
        if (isUndoneBefore)
            Assert.Equal(before, await app.ExecuteAsync("select finished_at::text, cancel_requested_at::text from framework.operations order by id").ConfigureAwait(false));
    });

    /// <summary>Somebody else started it again on purpose, and this operator asked for the opposite.</summary>
    [DatabaseFact]
    public Task ACancellationNeverRunsAnOperationForward() => CellApp.RunAsync(async app =>
    {
        var control = new ControlApp(app, new DrainPart(static (_, _, _) => throw new InvalidOperationException("It must not run.")));
        await control.AddAsync(Old, "cell.drain", Input, "failed").ConfigureAwait(false);
        Task<(int Code, string Output)>? cancelling = null;
        await control.LockAsync(async _ =>
        {
            cancelling = control.RunAsync("operation:cancel", Old.ToString());
            await CellApp.WaitAsync(async () => (await app.ExecuteAsync("select 1 from framework.operations where cancel_requested_at is not null").ConfigureAwait(false)).Length > 0).ConfigureAwait(false);
            await app.ExecuteAsync("update framework.operations set cancel_requested_at = null").ConfigureAwait(false);
        }).ConfigureAwait(false);

        var (code, output) = await cancelling!.ConfigureAwait(false);

        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains("started", output, StringComparison.Ordinal);
        Assert.Equal(["pending"], await app.ExecuteAsync(Status).ConfigureAwait(false));
    });

    /// <summary>The first undo left nothing behind, so a retry that never ran has nothing to undo either.</summary>
    [DatabaseFact]
    public Task AnUndoneOperationIsNotUndoneTwice() => CellApp.RunAsync(async app =>
    {
        var undone = 0;
        var control = new ControlApp(app, new DrainPart(static (_, _, _) => Task.CompletedTask, _ =>
        {
            undone++;
            return Task.CompletedTask;
        }));
        await control.AddAsync(Old, "cell.drain", Input, "running").ConfigureAwait(false);
        await control.RunAsync("operation:cancel", Old.ToString()).ConfigureAwait(false);
        await control.UseAsync(static services => new OperationTable(services.GetRequiredService<ControlDatabase>().Sql).RetryAsync(Old, mayTurnAround: true, CellApp.Token)).ConfigureAwait(false);
        Assert.Equal(["pending"], await app.ExecuteAsync(Status).ConfigureAwait(false));

        Assert.Equal(CommandExitCodes.Success, (await control.RunAsync("operation:cancel", Old.ToString()).ConfigureAwait(false)).Code);

        Assert.Equal(1, undone);
        Assert.Equal(["cancelled"], await app.ExecuteAsync(Status).ConfigureAwait(false));
    });

    [DatabaseFact]
    public Task AnInterruptedCancellationSaysHowToGoOn() => CellApp.RunAsync(async app =>
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(CellApp.Token);
        var isStopped = false;
        var control = new ControlApp(app, new DrainPart(static (_, _, _) => Task.CompletedTask, async _ =>
        {
            if (isStopped)
                return;
            await stop.CancelAsync().ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
        }));
        await control.AddAsync(Old, "cell.drain", Input, "running").ConfigureAwait(false);

        var (code, output) = await control.RunAsync(stop.Token, "operation:cancel", Old.ToString()).ConfigureAwait(false);

        Assert.Equal(CommandExitCodes.Interrupted, code);
        Assert.Contains($"'operation:cancel {Old}'", output, StringComparison.Ordinal);
        Assert.DoesNotContain("operation:retry", output, StringComparison.Ordinal);
        output = (await control.RunAsync("test:drain", "new").ConfigureAwait(false)).Output;
        Assert.Contains($"'operation:cancel {Old}'", output, StringComparison.Ordinal);
        Assert.DoesNotContain("operation:retry", output, StringComparison.Ordinal);
        isStopped = true;
        Assert.Equal(CommandExitCodes.Success, (await control.RunAsync("operation:cancel", Old.ToString()).ConfigureAwait(false)).Code);
        Assert.Equal(["cancelled", "failed"], await app.ExecuteAsync(Status).ConfigureAwait(false));
    });

    /// <summary>Runs the worker until it prints the text, and longer, so a second problem would show.</summary>
    private static async Task<string> WorkAsync(ControlApp control, string text)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(CellApp.Token);
        stop.CancelAfter(TimeSpan.FromSeconds(3));
        var (code, output) = await control.RunAsync(stop.Token, "control:work").ConfigureAwait(false);
        Assert.Equal(CommandExitCodes.Success, code);
        Assert.Equal(2, output.Split("tries again every second").Length);
        Assert.Contains(text, output, StringComparison.Ordinal);
        return output;
    }
}
