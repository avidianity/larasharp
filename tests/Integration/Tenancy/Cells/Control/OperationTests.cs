using Larasharp.Framework.Console;
using Larasharp.Framework.Console.IO;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Operations;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control;

public sealed class OperationTests
{
    private const string Rows = "select status, coalesce(step, '-'), coalesce(error, '-') from framework.operations order by id";

    [DatabaseFact]
    public Task ACommandRunsItsOperation() => CellApp.RunAsync(async app =>
    {
        List<string> cells = [];
        var control = new ControlApp(app, new DrainPart(async (cell, run, token) =>
        {
            await run.StepAsync("first", token).ConfigureAwait(false);
            Assert.Equal("running first -", (await app.ExecuteAsync(Rows).ConfigureAwait(false))[^1]);
            await run.StepAsync("second", token).ConfigureAwait(false);
            cells.Add(cell);
        }));

        var (code, output) = await control.RunAsync("test:drain", "cell-a").ConfigureAwait(false);

        Assert.Equal(CommandExitCodes.Success, code);
        Assert.Contains("  second", output, StringComparison.Ordinal);
        Assert.Equal(["done second -"], await app.ExecuteAsync(Rows).ConfigureAwait(false));
        Assert.Equal(["cell-a"], cells);
        Assert.Equal(
            [$"cell.drain {{\"cell\": \"cell-a\"}} {Environment.UserName} True"],
            await app.ExecuteAsync("select action, input::text, requested_by, finished_at >= started_at from framework.operations").ConfigureAwait(false));

        await control.RunAsync("test:drain", "cell-a").ConfigureAwait(false);
        Assert.Equal(["cell-a", "cell-a"], cells);
        Assert.Equal(2, (await app.ExecuteAsync(Rows).ConfigureAwait(false)).Length);
    });

    [DatabaseFact]
    public Task AFailedOperationRunsAgainWithTheSameId() => CellApp.RunAsync(async app =>
    {
        List<Guid> ids = [];
        Exception? failure = new TenancyException("Stop the old workers first.");
        var control = new ControlApp(app, new DrainPart((_, run, _) =>
        {
            ids.Add(run.Id);
            return failure is null ? Task.CompletedTask : throw failure;
        }));

        var (code, output) = await control.RunAsync("test:drain", "cell-a").ConfigureAwait(false);
        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains("Stop the old workers first.", output, StringComparison.Ordinal);
        Assert.Equal(["failed - Stop the old workers first."], await app.ExecuteAsync(Rows).ConfigureAwait(false));

        failure = new InvalidOperationException("topsecret");
        Assert.Equal(CommandExitCodes.Failure, (await control.RunAsync("test:drain", "cell-a").ConfigureAwait(false)).Code);
        Assert.Contains("InvalidOperationException", Assert.Single(await app.ExecuteAsync(Rows).ConfigureAwait(false)), StringComparison.Ordinal);
        Assert.Empty(await app.ExecuteAsync("select 1 from framework.operations where error like '%topsecret%'").ConfigureAwait(false));

        failure = null;
        Assert.Equal(CommandExitCodes.Success, (await control.RunAsync("operation:retry", ids[0].ToString()).ConfigureAwait(false)).Code);
        Assert.Equal(["done - -"], await app.ExecuteAsync(Rows).ConfigureAwait(false));
        Assert.Equal([ids[0], ids[0], ids[0]], ids);

        await control.RunAsync("operation:retry", ids[0].ToString()).ConfigureAwait(false);
        Assert.Equal(3, ids.Count);
    });

    [DatabaseTheory]
    [InlineData("cell.retire", "{}", "does not know the action cell.retire")]
    [InlineData("cell.drain", """{"cell":"cell-a","more":1}""", "The input of cell.drain is not valid")]
    [InlineData("cell.drain", "{}", "The input of cell.drain is not valid")]
    [InlineData("cell.drain", "null", "The input of cell.drain is not valid")]
    public Task AnOperationThatNobodyUnderstandsFails(string action, string input, string expected) => CellApp.RunAsync(async app =>
    {
        var control = new ControlApp(app, new DrainPart((_, _, _) => throw new InvalidOperationException("It must not run.")));
        var id = Guid.CreateVersion7();
        await AddAsync(app, id, action, input, "pending").ConfigureAwait(false);

        var (code, output) = await control.RunAsync("operation:retry", id.ToString()).ConfigureAwait(false);

        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains(expected, output, StringComparison.Ordinal);
    });

    [DatabaseFact]
    public Task TwoProcessesNeverWorkTogether() => CellApp.RunAsync(async app =>
    {
        var isInside = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var mayEnd = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        List<string> cells = [];
        var first = new ControlApp(app, new DrainPart(async (cell, _, token) =>
        {
            cells.Add(cell);
            isInside.TrySetResult();
            if (cells.Count == 1)
                await mayEnd.Task.WaitAsync(token).ConfigureAwait(false);
        }));
        var running = first.RunAsync("test:drain", "cell-a");
        await isInside.Task.WaitAsync(CellApp.Token).ConfigureAwait(false);
        await AddAsync(app, Guid.CreateVersion7(), "cell.drain", """{"cell":"cell-b"}""", "pending").ConfigureAwait(false);

        await first.UseAsync(async services =>
        {
            var worker = services.GetRequiredService<OperationWorker>();
            var output = new ConsoleOutput(TextWriter.Null);
            Assert.False(await worker.TryRunNextAsync(output, CellApp.Token).ConfigureAwait(false));
            Assert.Equal(["cell-a"], cells);
            mayEnd.SetResult();
            Assert.Equal(CommandExitCodes.Success, (await running.ConfigureAwait(false)).Code);
            await CellApp.WaitAsync(() => worker.TryRunNextAsync(output, CellApp.Token)).ConfigureAwait(false);
            Assert.Equal(["cell-a", "cell-b"], cells);
            Assert.False(await worker.TryRunNextAsync(output, CellApp.Token).ConfigureAwait(false));
        }).ConfigureAwait(false);
    });

    [DatabaseFact]
    public Task AProcessThatLostItsLockStartsNoStepAndTheNextOneContinues() => CellApp.RunAsync(async app =>
    {
        var isCut = false;
        List<string> steps = [];
        ControlApp? control = null;
        control = new ControlApp(app, new DrainPart(async (_, run, token) =>
        {
            steps.Add("start");
            if (!isCut)
            {
                isCut = true;
                await control!.CutAsync().ConfigureAwait(false);
            }

            await run.StepAsync("change", token).ConfigureAwait(false);
            steps.Add("change");
        }));

        var (code, output) = await control.RunAsync("test:drain", "cell-a").ConfigureAwait(false);

        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains("lost its connection", output, StringComparison.Ordinal);
        Assert.Equal(["start"], steps);
        Assert.Equal(["running - -"], await app.ExecuteAsync(Rows).ConfigureAwait(false));

        await AddAsync(app, Guid.Empty, "cell.drain", """{"cell":"cell-b"}""", "pending").ConfigureAwait(false);
        Assert.Equal(CommandExitCodes.Success, (await control.RunAsync("test:drain", "cell-a").ConfigureAwait(false)).Code);
        Assert.Equal(["start", "start", "change"], steps);
        Assert.Equal(["pending - -", "done change -"], await app.ExecuteAsync(Rows).ConfigureAwait(false));
    });

    [DatabaseFact]
    public Task AStoppedWorkerLeavesItsOperationForTheNextOne() => CellApp.RunAsync(async app =>
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(CellApp.Token);
        var control = new ControlApp(app, new DrainPart(async (_, _, token) =>
        {
            await stop.CancelAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }));
        var work = control.RunAsync(stop.Token, "control:work");
        await AddAsync(app, Guid.CreateVersion7(), "cell.drain", """{"cell":"cell-a"}""", "pending").ConfigureAwait(false);

        Assert.Equal(CommandExitCodes.Success, (await work.ConfigureAwait(false)).Code);
        Assert.Equal(["running - -"], await app.ExecuteAsync(Rows).ConfigureAwait(false));
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync().ConfigureAwait(false);
        Assert.Equal(CommandExitCodes.Interrupted, (await control.RunAsync(cancelled.Token, "test:drain", "cell-a").ConfigureAwait(false)).Code);
    });

    [DatabaseFact]
    public Task AWrongCallSaysWhatToDo() => CellApp.RunAsync(async app =>
    {
        var control = new ControlApp(app);
        Assert.Contains("looks like", (await control.RunAsync("operation:retry", "7").ConfigureAwait(false)).Output, StringComparison.Ordinal);
        Assert.Contains("There is no operation", (await control.RunAsync("operation:retry", Guid.Empty.ToString()).ConfigureAwait(false)).Output, StringComparison.Ordinal);

        app.Set("DB_PASSWORD", "wrong-password");
        var (code, output) = await control.RunAsync("operation:retry", Guid.Empty.ToString()).ConfigureAwait(false);
        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains("28P01", output, StringComparison.Ordinal);
        app.Set("DB_PORT", "1");
        Assert.Contains("does not answer", (await control.RunAsync("operation:retry", Guid.Empty.ToString()).ConfigureAwait(false)).Output, StringComparison.Ordinal);
        app.Set("DB_PORT", "none");
        (code, output) = await control.RunAsync("control:work").ConfigureAwait(false);
        Assert.Equal(CommandExitCodes.Invalid, code);
        Assert.Contains("DB_PORT", output, StringComparison.Ordinal);
    });

    private static Task<string[]> AddAsync(CellApp app, Guid id, string action, string input, string status) => app.ExecuteAsync(
        $"insert into framework.operations (id, action, input, status, requested_by) values ('{id}', '{action}', '{input}', '{status}', 'test')");
}
