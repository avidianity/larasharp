using Larasharp.Framework.Console;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Cells;

/// <summary>Stops the commands at each of their steps, and then goes on or goes back.</summary>
public sealed class CellInterruptionTests
{
    private const int MaxSteps = 20;
    private static readonly string[] Names = [.. Enumerable.Range(1, MaxSteps).Select(static step => $"cell-{step}")];

    [DatabaseTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ACreationContinuesOrGoesBack(bool isCancelled) => CellTool.RunAsync(Names, async tool =>
    {
        await tool.StartProcessesAsync().ConfigureAwait(false);
        var step = 0;
        while (await tool.StopAtAsync(++step, Create(tool, Names[step - 1])).ConfigureAwait(false))
        {
            var id = await tool.OperationAsync().ConfigureAwait(false);
            Assert.Equal("running", await tool.OneAsync($"select status from framework.operations where id = '{id}'").ConfigureAwait(false));
            if (isCancelled)
            {
                await tool.StopProcessesAsync().ConfigureAwait(false);
                await tool.SucceedAsync("operation:cancel", id).ConfigureAwait(false);
                Assert.Empty(await tool.App.ExecuteAsync("select name from framework.cells").ConfigureAwait(false));
                Assert.Empty(await tool.ListLoginsAsync().ConfigureAwait(false));
            }
            else
            {
                await tool.SucceedAsync(Create(tool, Names[step - 1])).ConfigureAwait(false);
                Assert.Equal("active", await tool.StatusAsync(Names[step - 1]).ConfigureAwait(false));
                Assert.Equal(step, (await tool.ListLoginsAsync().ConfigureAwait(false)).Length);
                Assert.Equal(id, await tool.OperationAsync().ConfigureAwait(false));
            }
        }

        Assert.InRange(step, 9, MaxSteps);
        Assert.Equal("active", await tool.StatusAsync(Names[step - 1]).ConfigureAwait(false));
    });

    /// <summary>A process that died after the cell opened has nothing to undo, because the cell can have tenants already.</summary>
    [DatabaseFact]
    public Task AnOpenCellHasNoWayBack() => CellTool.RunAsync(["cell-1"], async tool =>
    {
        await tool.StartProcessesAsync().ConfigureAwait(false);
        await tool.SucceedAsync(Create(tool, "cell-1")).ConfigureAwait(false);
        await tool.App.ExecuteAsync("update framework.operations set status = 'running', finished_at = null").ConfigureAwait(false);
        var id = await tool.OperationAsync().ConfigureAwait(false);

        Assert.Contains("no way back", await tool.FailAsync("operation:cancel", id).ConfigureAwait(false), StringComparison.Ordinal);
        await tool.SucceedAsync("operation:retry", id).ConfigureAwait(false);

        Assert.Equal("active", await tool.StatusAsync("cell-1").ConfigureAwait(false));
        Assert.Equal("done", await tool.OneAsync("select status from framework.operations").ConfigureAwait(false));
    });

    [DatabaseFact]
    public Task ACellWithRunningProcessesIsNotRemoved() => CellTool.RunAsync(["cell-1"], async tool =>
    {
        await tool.StartProcessesAsync().ConfigureAwait(false);
        Assert.True(await tool.StopAtAsync(5, Create(tool, "cell-1")).ConfigureAwait(false));
        var id = await tool.OperationAsync().ConfigureAwait(false);

        Assert.Contains("a running process: serve on host-1", await tool.FailAsync("operation:cancel", id).ConfigureAwait(false), StringComparison.Ordinal);
        Assert.Equal("creating", await tool.StatusAsync("cell-1").ConfigureAwait(false));
        await tool.StopProcessesAsync().ConfigureAwait(false);
        await tool.SucceedAsync("operation:cancel", id).ConfigureAwait(false);
        Assert.Empty(await tool.ListLoginsAsync().ConfigureAwait(false));
    });

    [DatabaseTheory]
    [InlineData("cell:drain", "active", "draining", false)]
    [InlineData("cell:drain", "active", "draining", true)]
    [InlineData("cell:retire", "draining", "retired", false)]
    [InlineData("cell:retire", "draining", "retired", true)]
    public Task AChangeContinuesOrGoesBack(string command, string before, string after, bool isCancelled) => CellTool.RunAsync(["cell-1"], async tool =>
    {
        await tool.StartProcessesAsync().ConfigureAwait(false);
        await tool.SucceedAsync(Create(tool, "cell-1")).ConfigureAwait(false);
        await tool.StopProcessesAsync().ConfigureAwait(false);
        var login = await tool.LoginAsync("cell-1").ConfigureAwait(false);
        var step = 0;
        while (true)
        {
            await tool.App.ExecuteAsync($"update framework.cells set status = '{before}'; alter role {login} login").ConfigureAwait(false);
            if (!await tool.StopAtAsync(++step, command, "cell-1").ConfigureAwait(false))
                break;
            await tool.SucceedAsync(isCancelled ? "operation:cancel" : "operation:retry", await tool.OperationAsync().ConfigureAwait(false)).ConfigureAwait(false);
            await AssertAsync(isCancelled ? before : after, canLogin: isCancelled || command == "cell:drain").ConfigureAwait(false);
        }

        Assert.InRange(step, 2, MaxSteps);
        await AssertAsync(after, canLogin: command == "cell:drain").ConfigureAwait(false);

        async Task AssertAsync(string status, bool canLogin) => Assert.Equal(
            $"{status} {canLogin}",
            await tool.OneAsync("select status, rolcanlogin from framework.cells join pg_roles on rolname = database_login").ConfigureAwait(false));
    });

    [DatabaseFact]
    public Task TwoProcessesCreateOneCell() => CellTool.RunAsync(["cell-1"], async tool =>
    {
        await tool.StartProcessesAsync().ConfigureAwait(false);

        var results = await Task.WhenAll(tool.CreateAsync("cell-1"), tool.CreateAsync("cell-1")).ConfigureAwait(false);

        Assert.All(results, static result => Assert.True(result.Code == CommandExitCodes.Success, result.Output));
        Assert.Equal("active", await tool.StatusAsync("cell-1").ConfigureAwait(false));
        Assert.Single(await tool.ListLoginsAsync().ConfigureAwait(false));
    });

    /// <summary>The central database works, but the driver reports a plain socket error for the second server.</summary>
    [DatabaseFact]
    public async Task ALostServerIsExplainedAndTheCreationContinues()
    {
        // The check of the settings opens the first connection, and the creation of the login the second one.
        var openings = new ClosedOpenings(1, isCentral: false);
        await CellTool.RunAsync(["cell-1"], async tool =>
        {
            await tool.StartProcessesAsync().ConfigureAwait(false);

            Assert.Contains("A PostgreSQL server does not answer", await tool.FailAsync(Create(tool, "cell-1")).ConfigureAwait(false), StringComparison.Ordinal);
            Assert.Equal(0, openings.Left);
            Assert.Equal("failed", await tool.OneAsync("select status from framework.operations").ConfigureAwait(false));
            Assert.Empty(await tool.App.ExecuteAsync("select 1 from framework.cells").ConfigureAwait(false));

            await tool.SucceedAsync(Create(tool, "cell-1")).ConfigureAwait(false);
        }, openings).ConfigureAwait(false);
    }

    /// <summary>The process loses its lock while it waits, as it would with a restart of the server.</summary>
    [DatabaseFact]
    public Task ALostLockLeavesTheCreationToTheNextProcess() => CellTool.RunAsync(["cell-1"], async tool =>
    {
        var work = tool.CreateAsync("cell-1");
        await CellApp.WaitAsync(async () => (await tool.App.ExecuteAsync("select 1 from framework.operations where step like 'wait%'").ConfigureAwait(false)).Length == 1).ConfigureAwait(false);
        await tool.Control.CutAsync().ConfigureAwait(false);

        var (code, output) = await work.ConfigureAwait(false);

        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains("lost its connection", output, StringComparison.Ordinal);
        Assert.Equal("running creating", await tool.OneAsync("select operations.status, cells.status from framework.operations join framework.cells using (id)").ConfigureAwait(false));
        await tool.SucceedAsync("operation:cancel", await tool.OperationAsync().ConfigureAwait(false)).ConfigureAwait(false);
        Assert.Empty(await tool.ListLoginsAsync().ConfigureAwait(false));
    });

    private static string[] Create(CellTool tool, string cell) => tool.CreateArguments(cell, $"--server={tool.OtherServer}");
}
