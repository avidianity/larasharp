using Larasharp.Framework.Console;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Operations;
using Larasharp.Framework.Tenancy.Processes;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control;

/// <summary>After the first change of an action a tenant can be closed, so an error then stops every other operation.</summary>
public sealed class ChangeTests
{
    private const string Rows = "select input->>'cell', status from framework.operations order by id";
    private const string Input = """{"cell":"old"}""";
    private static readonly Guid Old = Guid.CreateVersion7();

    /// <summary>A shared helper does not know that its caller closed a tenant.</summary>
    [DatabaseTheory]
    [InlineData("routing", "has no row")]
    [InlineData("server", "has no login")]
    [InlineData("password", "is missing")]
    public Task ARefusalOfASharedHelperKeepsTheBlock(string helper, string expected) => CellApp.RunAsync(async app =>
    {
        ControlSettings? settings = null;
        var control = new ControlApp(app, new DrainPart(async (cell, run, token) =>
        {
            if (cell == "new")
                return;
            await run.StepAsync("close", token).ConfigureAwait(false);
            if (helper == "routing")
                await run.Session.TransactionAsync(() => CellRouting.RaiseAsync(run.Session, token), token).ConfigureAwait(false);
            if (helper == "server")
                settings!.Servers.Open("east.internal:5432");
            settings!.CellPassword("cell-a");
        }));
        await control.UseAsync(services =>
        {
            settings = services.GetRequiredService<ControlSettings>();
            return Task.CompletedTask;
        }).ConfigureAwait(false);
        await app.ExecuteAsync("delete from framework.cell_routing").ConfigureAwait(false);

        var output = await FailAsync(control, "test:drain", "old").ConfigureAwait(false);

        Assert.Contains(expected, output, StringComparison.Ordinal);
        Assert.Contains("operation:retry", await FailAsync(control, "test:drain", "new").ConfigureAwait(false), StringComparison.Ordinal);
        Assert.Equal(["old broken", "new failed"], await app.ExecuteAsync(Rows).ConfigureAwait(false));
    });

    [DatabaseTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AnActionCanPromiseThatNothingIsClosed(bool isUndo) => CellApp.RunAsync(async app =>
    {
        static async Task RefuseAsync(OperationRun run)
        {
            await run.StepAsync("check", CellApp.Token).ConfigureAwait(false);
            throw new NothingLeftClosedException("The disk is full.");
        }

        var control = new ControlApp(app, new DrainPart((cell, run, _) => cell == "old" ? RefuseAsync(run) : Task.CompletedTask, RefuseAsync));
        await control.AddAsync(Old, "cell.drain", Input, "running").ConfigureAwait(false);

        var output = await FailAsync(control, isUndo ? "operation:cancel" : "operation:retry", Old.ToString()).ConfigureAwait(false);

        Assert.Contains("The disk is full.", output, StringComparison.Ordinal);
        Assert.DoesNotContain("half done", output, StringComparison.Ordinal);
        Assert.Equal(CommandExitCodes.Success, (await control.RunAsync("test:drain", "new").ConfigureAwait(false)).Code);
        Assert.Equal(["old failed", "new done"], await app.ExecuteAsync(Rows).ConfigureAwait(false));
    });

    /// <summary>An action cannot change the central database without this mark, because it writes only through its session.</summary>
    [DatabaseTheory]
    [InlineData("nothing", "failed")]
    [InlineData("check", "failed")]
    [InlineData("step", "broken")]
    [InlineData("statement", "broken")]
    [InlineData("transaction", "broken")]
    public Task AnErrorBlocksOnlyAfterTheFirstChange(string work, string expected) => CellApp.RunAsync(async app =>
    {
        CentralDatabase? central = null;
        async Task FailAsync(OperationRun run)
        {
            if (work == "check")
                await new OperationTable(central!.Sql).FindAsync(run.Id, CellApp.Token).ConfigureAwait(false);
            if (work == "step")
                await run.StepAsync("close", CellApp.Token).ConfigureAwait(false);
            if (work == "statement")
                await new OperationTable(run.Session.Sql).FindAsync(run.Id, CellApp.Token).ConfigureAwait(false);
            if (work == "transaction")
                await run.Session.TransactionAsync(static () => Task.FromResult(true), CellApp.Token).ConfigureAwait(false);
            throw new InvalidOperationException("topsecret");
        }

        var control = new ControlApp(app, new DrainPart((_, run, _) => FailAsync(run), FailAsync));
        await control.UseAsync(async services =>
        {
            central = services.GetRequiredService<CentralDatabase>();
            await ChangeTests.FailAsync(control, "test:drain", "old").ConfigureAwait(false);
            Assert.Equal([$"old {expected}"], await app.ExecuteAsync(Rows).ConfigureAwait(false));

            // The second run starts from a state where nothing was closed, so the same rule counts for it.
            await ChangeTests.FailAsync(control, "test:drain", "old").ConfigureAwait(false);
            Assert.Equal([$"old {expected}"], await app.ExecuteAsync(Rows).ConfigureAwait(false));
            var id = (await app.ExecuteAsync("select id from framework.operations").ConfigureAwait(false)).Single();
            await ChangeTests.FailAsync(control, "operation:cancel", id).ConfigureAwait(false);
            Assert.Equal([$"old {expected}"], await app.ExecuteAsync(Rows).ConfigureAwait(false));
        }).ConfigureAwait(false);
    });

    /// <summary>The dead process can have closed a tenant, so this run must not end the block before its own first change either.</summary>
    [DatabaseTheory]
    [InlineData("operation:retry")]
    [InlineData("operation:cancel")]
    public Task AnEarlyErrorKeepsTheBlockOfAnInterruptedRun(string command) => CellApp.RunAsync(async app =>
    {
        var control = new ControlApp(app, new DrainPart(
            static (_, _, _) => throw new TenancyException("The server is away."), static _ => throw new TenancyException("The server is away.")));
        await control.AddAsync(Old, "cell.drain", Input, "running").ConfigureAwait(false);

        for (var run = 0; run < 2; run++)
        {
            await FailAsync(control, command, Old.ToString()).ConfigureAwait(false);
            Assert.Equal(["old broken"], await app.ExecuteAsync(Rows).ConfigureAwait(false));
        }
    });

    /// <summary>The operator gave it up, so no command may run it forward by surprise.</summary>
    [DatabaseFact]
    public Task ABrokenCancellationGoesOnlyForwardWhenTheOperatorAsksForIt() => CellApp.RunAsync(async app =>
    {
        var work = 0;
        Exception? failure = new InvalidOperationException("topsecret");
        var control = new ControlApp(app, new DrainPart(
            (_, _, _) =>
            {
                work++;
                return Task.CompletedTask;
            },
            _ => failure is null ? Task.CompletedTask : throw failure));
        await control.AddAsync(Old, "cell.drain", Input, "running").ConfigureAwait(false);

        AssertAdvice(await FailAsync(control, "operation:cancel", Old.ToString()).ConfigureAwait(false));
        AssertAdvice(await FailAsync(control, "test:drain", "new").ConfigureAwait(false));
        AssertAdvice(await FailAsync(control, "test:drain", "old").ConfigureAwait(false));
        Assert.Equal(0, work);
        Assert.Equal(["old broken", "new failed"], await app.ExecuteAsync(Rows).ConfigureAwait(false));

        failure = null;
        Assert.Equal(CommandExitCodes.Success, (await control.RunAsync("operation:cancel", Old.ToString()).ConfigureAwait(false)).Code);
        Assert.Equal(0, work);
        Assert.Equal(["old cancelled", "new failed"], await app.ExecuteAsync(Rows).ConfigureAwait(false));
    });

    private static void AssertAdvice(string output)
    {
        var cancel = output.IndexOf($"'operation:cancel {Old}'", StringComparison.Ordinal);
        var retry = output.IndexOf($"'operation:retry {Old}' instead runs it forward", StringComparison.Ordinal);
        Assert.True(cancel >= 0 && retry > cancel, output);
    }

    private static async Task<string> FailAsync(ControlApp control, params string[] args)
    {
        var (code, output) = await control.RunAsync(args).ConfigureAwait(false);
        Assert.Equal(CommandExitCodes.Failure, code);
        return output;
    }
}
