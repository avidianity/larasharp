using Larasharp.Framework.Console;
using Larasharp.Framework.Console.IO;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Operations;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control;

/// <summary>An operator can give an operation up, and no command runs one that somebody else started.</summary>
public sealed class CancelTests
{
    private const string Rows = "select input->>'cell', status, coalesce(error, '-') from framework.operations order by id";
    private static readonly Guid Interrupted = Guid.CreateVersion7();

    [DatabaseFact]
    public Task ACommandRunsOnlyItsOwnOperation() => CellApp.RunAsync(async app =>
    {
        List<string> cells = [];
        var control = new ControlApp(app, new DrainPart((cell, _, _) =>
        {
            cells.Add(cell);
            return Task.CompletedTask;
        }));
        var output = "";
        await control.LockAsync(async _ =>
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(CellApp.Token);
            var waiting = control.RunAsync(stop.Token, "test:drain", "typo");
            await CellApp.WaitAsync(async () => (await app.ExecuteAsync(Rows).ConfigureAwait(false)).Length > 0).ConfigureAwait(false);
            await stop.CancelAsync().ConfigureAwait(false);
            (var code, output) = await waiting.ConfigureAwait(false);
            Assert.Equal(CommandExitCodes.Interrupted, code);
        }).ConfigureAwait(false);
        var id = (await app.ExecuteAsync("select id from framework.operations").ConfigureAwait(false)).Single();
        Assert.Contains($"'operation:retry {id}'", output, StringComparison.Ordinal);
        Assert.Contains($"'operation:cancel {id}'", output, StringComparison.Ordinal);

        Assert.Equal(CommandExitCodes.Success, (await control.RunAsync("test:drain", "good").ConfigureAwait(false)).Code);
        Assert.Equal(["good"], cells);
        Assert.Equal(["typo pending -", "good done -"], await app.ExecuteAsync(Rows).ConfigureAwait(false));

        var (cancelled, text) = await control.RunAsync("operation:cancel", id).ConfigureAwait(false);
        Assert.Equal(CommandExitCodes.Success, cancelled);
        Assert.Contains("is cancelled", text, StringComparison.Ordinal);
        Assert.Equal(["typo failed It was cancelled.", "good done -"], await app.ExecuteAsync(Rows).ConfigureAwait(false));

        Assert.Equal(CommandExitCodes.Success, (await control.RunAsync("test:drain", "typo").ConfigureAwait(false)).Code);
        Assert.Equal(["typo done -", "good done -"], await app.ExecuteAsync(Rows).ConfigureAwait(false));
    });

    /// <summary>The interrupted one can have closed a tenant, so nothing else starts before the operator decides about it.</summary>
    [DatabaseFact]
    public Task ANewCommandNamesAnInterruptedOperation() => CellApp.RunAsync(async app =>
    {
        List<string> work = [];
        var control = new ControlApp(app, Recording(work));
        await control.AddAsync(Interrupted, "cell.drain", """{"cell":"old"}""", "running").ConfigureAwait(false);

        var (code, output) = await control.RunAsync("test:drain", "new").ConfigureAwait(false);

        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains($"'operation:cancel {Interrupted}'", output, StringComparison.Ordinal);
        Assert.Contains("\"old\"", output, StringComparison.Ordinal);
        Assert.Empty(work);
        Assert.Equal(CommandExitCodes.Success, (await control.RunAsync("operation:cancel", Interrupted.ToString()).ConfigureAwait(false)).Code);
        Assert.Equal(CommandExitCodes.Success, (await control.RunAsync("test:drain", "new").ConfigureAwait(false)).Code);
        Assert.Equal(["undo", "new"], work);
        Assert.Equal(["old failed It was cancelled.", "new done -"], await app.ExecuteAsync(Rows).ConfigureAwait(false));
    });

    [DatabaseFact]
    public Task AFailedOperationIsUndoneAlsoAfterARetry() => CellApp.RunAsync(async app =>
    {
        List<string> work = [];
        var control = new ControlApp(app, Recording(work, new TenancyException("The disk is full.")));
        await control.RunAsync("test:drain", "cell-a").ConfigureAwait(false);
        var id = (await app.ExecuteAsync("select id from framework.operations").ConfigureAwait(false)).Single();
        await control.UseAsync(services => new OperationTable(services.GetRequiredService<CentralDatabase>().Sql)
            .RetryAsync(new Guid(id), CellApp.Token)).ConfigureAwait(false);
        Assert.Equal(["cell-a pending -"], await app.ExecuteAsync(Rows).ConfigureAwait(false));

        await control.RunAsync("operation:cancel", id).ConfigureAwait(false);

        Assert.Equal(["cell-a", "undo"], work);
        Assert.Equal(["cell-a failed It was cancelled."], await app.ExecuteAsync(Rows).ConfigureAwait(false));
    });

    /// <summary>The running process ends its run first. When that run fails, the undo must still come.</summary>
    [DatabaseTheory]
    [InlineData(true, CommandExitCodes.Success, "cell-a failed It was cancelled.", "is cancelled")]
    [InlineData(false, CommandExitCodes.Failure, "cell-a done -", "is already done")]
    public Task ACancellationWaitsForTheRunningProcess(bool fails, int expectedCode, string expectedRow, string expectedText) => CellApp.RunAsync(async app =>
    {
        var isInside = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        var mayEnd = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var undone = 0;
        var control = new ControlApp(app, new DrainPart(
            async (_, run, token) =>
            {
                isInside.SetResult(run.Id);
                await mayEnd.Task.WaitAsync(token).ConfigureAwait(false);
                if (fails)
                    throw new TenancyException("The disk is full.");
            },
            _ =>
            {
                undone++;
                return Task.CompletedTask;
            }));
        var running = control.RunAsync("test:drain", "cell-a");
        var cancelling = control.RunAsync("operation:cancel", (await isInside.Task.WaitAsync(CellApp.Token).ConfigureAwait(false)).ToString());
        await CellApp.WaitAsync(async () => (await app.ExecuteAsync("select 1 from framework.operations where cancel_requested_at is not null").ConfigureAwait(false)).Length > 0).ConfigureAwait(false);
        Assert.Equal(0, undone);
        mayEnd.SetResult();

        var (code, output) = await cancelling.ConfigureAwait(false);

        Assert.Equal(expectedCode, code);
        Assert.Contains(expectedText, output, StringComparison.Ordinal);
        Assert.Equal(expectedCode == CommandExitCodes.Success ? CommandExitCodes.Failure : CommandExitCodes.Success, (await running.ConfigureAwait(false)).Code);
        Assert.Equal(fails ? 1 : 0, undone);
        Assert.Equal([expectedRow], await app.ExecuteAsync(Rows).ConfigureAwait(false));
    });

    /// <summary>After the switch of a move there is no way back, so the operator must be able to go on.</summary>
    [DatabaseFact]
    public Task AnActionWithoutAWayBackCanStillGoOn() => CellApp.RunAsync(async app =>
    {
        List<string> work = [];
        var control = new ControlApp(app, new DrainPart(
            (cell, _, _) =>
            {
                work.Add(cell);
                return Task.CompletedTask;
            },
            static _ => throw new TenancyException("The tenant has moved.")));
        await control.AddAsync(Interrupted, "cell.drain", """{"cell":"cell-a"}""", "running").ConfigureAwait(false);

        var (code, output) = await control.RunAsync("operation:cancel", Interrupted.ToString()).ConfigureAwait(false);

        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains("could not be cancelled: The tenant has moved.", output, StringComparison.Ordinal);
        Assert.Equal(CommandExitCodes.Success, (await control.RunAsync("operation:retry", Interrupted.ToString()).ConfigureAwait(false)).Code);
        Assert.Equal(["cell-a"], work);
    });

    /// <summary>The process that undoes an operation can die too.</summary>
    [DatabaseFact]
    public Task TheWorkerContinuesACancellation() => CellApp.RunAsync(async app =>
    {
        List<string> work = [];
        var control = new ControlApp(app, Recording(work));
        await control.AddAsync(Interrupted, "cell.drain", """{"cell":"cell-a"}""", "running").ConfigureAwait(false);
        await app.ExecuteAsync("update framework.operations set cancel_requested_at = now()").ConfigureAwait(false);

        await control.UseAsync(async services => Assert.True(await services.GetRequiredService<OperationWorker>()
            .TryRunNextAsync(new ConsoleOutput(TextWriter.Null), CellApp.Token).ConfigureAwait(false))).ConfigureAwait(false);

        Assert.Equal(["undo"], work);
        Assert.Equal(["cell-a failed It was cancelled."], await app.ExecuteAsync(Rows).ConfigureAwait(false));
    });

    private static DrainPart Recording(List<string> work, Exception? failure = null) => new(
        (cell, _, _) =>
        {
            work.Add(cell);
            return failure is null ? Task.CompletedTask : throw failure;
        },
        _ =>
        {
            work.Add("undo");
            return Task.CompletedTask;
        });
}
