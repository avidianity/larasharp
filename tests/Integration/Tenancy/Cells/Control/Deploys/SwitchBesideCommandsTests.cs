using Larasharp.Framework.Console;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Deploys;

/// <summary>Other commands that run at the same time as <c>cell:switch</c> or <c>cell:check</c>.</summary>
[Trait("Category", "Integration")]
public sealed class SwitchBesideCommandsTests
{
    /// <summary>The new processes run, so <c>cell:retire</c> changes nothing.</summary>
    [DatabaseTheory]
    [InlineData("cell:drain", CommandExitCodes.Success, "draining")]
    [InlineData("cell:retire", CommandExitCodes.Failure, "active")]
    public Task ACellCommandWaitsForTheSwitch(string command, int expected, string status) => DeployTool.RunAsync(async tool =>
    {
        var url = await tool.StartNewAsync().ConfigureAwait(false);
        Task<(int Code, string Output)>? other = null;

        var (code, output) = await tool.InterruptAsync("send the requests", async () =>
        {
            other = tool.Cell.Control.RunAsync(command, "cell-a");
            await CellApp.WaitAsync(async () => await CountAsync(tool).ConfigureAwait(false) == 2).ConfigureAwait(false);
        }, tool.SwitchArguments(url)).ConfigureAwait(false);
        var (otherCode, otherOutput) = await tool.FinishAsync(other!).ConfigureAwait(false);

        Assert.True(code == CommandExitCodes.Success, output);
        Assert.True(otherCode == expected, otherOutput);
        Assert.Equal([$"{status} 1.0.1 {url}"], await tool.App.ExecuteAsync("select status, version, api_url from framework.cells").ConfigureAwait(false));
    });

    [DatabaseTheory]
    [InlineData("cell:drain", CommandExitCodes.Success, "may stop now")]
    [InlineData("cell:retire", CommandExitCodes.Failure, "Cell 'cell-a' is retired.")]
    public Task TheSwitchWaitsForACellCommand(string command, int expected, string message) => DeployTool.RunAsync(async tool =>
    {
        var url = await tool.StartNewAsync().ConfigureAwait(false);
        if (expected == CommandExitCodes.Failure)
        {
            // Only an empty cell without processes can go, and the control login must be allowed to block its login.
            await tool.App.ExecuteAsync($"""
                delete from framework.cell_instances where role = 'serve';
                grant {tool.Cell.Login.Name} to {tool.Cell.Operator.Name} with admin true, inherit true
                """).ConfigureAwait(false);
        }

        Task<(int Code, string Output)>? work = null;

        var (otherCode, otherOutput) = await tool.InterruptAsync("wait for the routers", async () =>
        {
            // The command reads the cell before the other one ends it, and its operation waits.
            work = tool.Cell.Control.RunAsync(tool.SwitchArguments(url));
            await CellApp.WaitAsync(async () => work.IsCompleted || await CountAsync(tool).ConfigureAwait(false) == 2).ConfigureAwait(false);
        }, command, "cell-a").ConfigureAwait(false);
        var (code, output) = await tool.FinishAsync(work!).ConfigureAwait(false);

        Assert.True(otherCode == CommandExitCodes.Success, otherOutput);
        Assert.True(code == expected, output);
        Assert.Contains(message, output, StringComparison.Ordinal);
    });

    /// <summary>The database of the new tenant was not in the list, so nobody knows whether the check was complete.</summary>
    [DatabaseFact]
    public Task ATenantThatIsCreatedDuringTheCheckMakesItIncomplete() => DeployTool.RunAsync(async tool =>
    {
        await tool.Cell.CreateCompleteAsync("acme").ConfigureAwait(false);
        await tool.CheckAsync(0).ConfigureAwait(false);
        Task<(int Code, string Output)> check;
        var hold = new Npgsql.NpgsqlConnection(tool.App.ServerOf(await tool.Cell.DatabaseOfAsync("acme").ConfigureAwait(false)));
        await using (hold.ConfigureAwait(false))
        {
            await hold.OpenAsync(CellApp.Token).ConfigureAwait(false);
            using var command = new Npgsql.NpgsqlCommand("begin; lock table public.migrations in access exclusive mode", hold);
            await command.ExecuteNonQueryAsync(CellApp.Token).ConfigureAwait(false);
            check = tool.Cell.Control.RunAsync("cell:check", "cell-a", $"--description={tool.App.Workspace.PathOf("cell.json")}");
            await CellApp.WaitAsync(async () =>
                check.IsCompleted || (await tool.App.ExecuteAsync("select 1 from pg_locks where relation is not null and not granted and mode = 'AccessShareLock'").ConfigureAwait(false)).Length > 0).ConfigureAwait(false);
            var (created, text) = await tool.Cell.CreateAsync("beta").ConfigureAwait(false);
            Assert.True(created == CommandExitCodes.Success, text);
        }

        var (code, output) = await check.ConfigureAwait(false);

        Assert.True(code == CommandExitCodes.Failure, output);
        Assert.Contains("Another command changed a tenant or a cell during the check, so run the check again.", output, StringComparison.Ordinal);
        Assert.DoesNotContain("may go to cell", output, StringComparison.Ordinal);
    });

    /// <summary>The next command must learn which switch died, but not read its whole description.</summary>
    [DatabaseFact]
    public Task ARefusalBesideAnUnfinishedSwitchIsShort() => DeployTool.RunAsync(async tool =>
    {
        var url = await tool.StartNewAsync().ConfigureAwait(false);
        await Releases.ControlKiller.KillAsync(tool.Cell, "wait for version", tool.SwitchArguments(url)).ConfigureAwait(false);

        var output = await tool.FailAsync("cell:drain", "cell-a").ConfigureAwait(false);

        Assert.Contains("(cell.switch ", output, StringComparison.Ordinal);
        Assert.Contains(url, output, StringComparison.Ordinal);
        Assert.Contains("1.0.1", output, StringComparison.Ordinal);
        Assert.DoesNotContain("description", output, StringComparison.Ordinal);
        Assert.DoesNotContain("...", output, StringComparison.Ordinal);
    });

    private static async Task<int> CountAsync(DeployTool tool) =>
        (await tool.App.ExecuteAsync("select 1 from framework.operations").ConfigureAwait(false)).Length;
}
