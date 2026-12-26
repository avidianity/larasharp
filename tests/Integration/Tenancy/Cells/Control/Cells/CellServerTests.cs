using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Cells;

/// <summary>Retires cells whose PostgreSQL server died, or has no login in the settings of the control tool.</summary>
public sealed class CellServerTests
{
    private const string Dead = "127.0.0.1:1";

    [DatabaseTheory]
    [InlineData(true, "server '127.0.0.1:1'")]
    [InlineData(false, "no login for the PostgreSQL server '127.0.0.1:1'")]
    public Task ADeadServerStopsTheRetirementBeforeItsFirstChange(bool hasLogin, string expected) => CellTool.RunAsync(["cell-a", "cell-b"], async tool =>
    {
        await CreateAsync(tool, "cell-a", "cell-b").ConfigureAwait(false);
        await tool.App.ExecuteAsync($"update framework.cells set database_server = '{Dead}' where name = 'cell-a'").ConfigureAwait(false);
        if (hasLogin)
            tool.App.Set("CONTROL_SERVER_DEAD", $"postgresql://control:topsecret@{Dead}");
        var login = await tool.LoginAsync("cell-a").ConfigureAwait(false);

        var refusal = await tool.FailAsync("cell:retire", "cell-a").ConfigureAwait(false);

        Assert.Contains(expected, refusal, StringComparison.Ordinal);
        Assert.Contains("--server-gone", refusal, StringComparison.Ordinal);
        Assert.DoesNotContain("topsecret", refusal, StringComparison.Ordinal);
        Assert.Equal("active", await tool.StatusAsync("cell-a").ConfigureAwait(false));
        Assert.Equal("failed", await tool.OperationStatusAsync().ConfigureAwait(false));
        Assert.Equal("True", await CanLoginAsync(tool, login).ConfigureAwait(false));
        await tool.SucceedAsync("cell:drain", "cell-b").ConfigureAwait(false);

        var output = await tool.SucceedAsync("cell:retire", "cell-a", "--server-gone").ConfigureAwait(false);

        Assert.Contains($"alter role {login} nologin", output, StringComparison.Ordinal);
        Assert.Equal("retired", await tool.StatusAsync("cell-a").ConfigureAwait(false));
        Assert.Equal("False", await CanLoginAsync(tool, login).ConfigureAwait(false));
    });

    /// <summary>The server dies after the first change. The cell is empty, so the other cells go on, and the same command finishes the work later.</summary>
    [DatabaseTheory]
    [InlineData("operation:retry")]
    [InlineData("operation:cancel")]
    public Task AServerThatDiesInTheMiddleBlocksNobody(string next) => CellTool.RunAsync(["cell-a", "cell-b"], async tool =>
    {
        await CreateAsync(tool, "cell-a", "cell-b").ConfigureAwait(false);
        var server = await tool.OneAsync("select database_server from framework.cells where name = 'cell-a'").ConfigureAwait(false);
        await StopWhenRetiredAsync(tool).ConfigureAwait(false);
        var id = await tool.OperationAsync().ConfigureAwait(false);
        await tool.App.ExecuteAsync($"update framework.cells set database_server = '{Dead}' where name = 'cell-a'").ConfigureAwait(false);

        await tool.FailAsync(next, id).ConfigureAwait(false);

        Assert.Equal("failed", await tool.OperationStatusAsync().ConfigureAwait(false));
        Assert.Equal("retired", await tool.StatusAsync("cell-a").ConfigureAwait(false));
        await tool.SucceedAsync("cell:drain", "cell-b").ConfigureAwait(false);

        await tool.App.ExecuteAsync($"update framework.cells set database_server = '{server}' where name = 'cell-a'").ConfigureAwait(false);
        var login = await tool.LoginAsync("cell-a").ConfigureAwait(false);
        if (next == "operation:cancel")
        {
            await tool.SucceedAsync(next, id).ConfigureAwait(false);
            Assert.Equal("active", await tool.StatusAsync("cell-a").ConfigureAwait(false));
            Assert.Equal("True", await CanLoginAsync(tool, login).ConfigureAwait(false));
        }

        await tool.SucceedAsync("cell:retire", "cell-a").ConfigureAwait(false);
        Assert.Equal("False", await CanLoginAsync(tool, login).ConfigureAwait(false));
    });

    [DatabaseFact]
    public Task AHalfCreatedCellGoesWithoutItsServer() => CellTool.RunAsync(["cell-a", "cell-b"], async tool =>
    {
        // The 5th step comes after the login exists on both servers.
        Assert.True(await tool.StopAtAsync(5, tool.CreateArguments("cell-a", $"--server={tool.OtherServer}")).ConfigureAwait(false));
        tool.App.Set("CONTROL_SERVER_OTHER", $"postgresql://control:topsecret@{Dead}");

        var refusal = await tool.FailAsync("operation:cancel", await tool.OperationAsync().ConfigureAwait(false)).ConfigureAwait(false);

        Assert.Contains("--server-gone", refusal, StringComparison.Ordinal);
        Assert.Equal("failed", await tool.OperationStatusAsync().ConfigureAwait(false));
        await tool.SucceedAsync("cell:retire", "cell-a", "--server-gone").ConfigureAwait(false);
        Assert.Empty(await tool.App.ExecuteAsync("select 1 from framework.cells").ConfigureAwait(false));
        Assert.Empty(await tool.ListLoginsAsync().ConfigureAwait(false));
    });

    [DatabaseFact]
    public Task ALoginOfAnotherOwnerStopsTheRetirementBeforeItsFirstChange() => CellTool.RunWithControlLoginAsync(["cell-a"], async (tool, control) =>
    {
        await CreateAsync(tool, "cell-a").ConfigureAwait(false);
        var login = await tool.LoginAsync("cell-a").ConfigureAwait(false);
        await tool.App.ExecuteAsync($"revoke {login} from {control.Name} cascade").ConfigureAwait(false);

        var refusal = await tool.FailAsync("cell:retire", "cell-a").ConfigureAwait(false);

        Assert.Contains($"grant {login} to {control.Name} with admin true, inherit true", refusal, StringComparison.Ordinal);
        Assert.Equal("active", await tool.StatusAsync("cell-a").ConfigureAwait(false));
        await tool.App.ExecuteAsync($"grant {login} to {control.Name} with admin true, inherit true").ConfigureAwait(false);
        await tool.SucceedAsync("cell:retire", "cell-a").ConfigureAwait(false);
    });

    private static async Task CreateAsync(CellTool tool, params string[] cells)
    {
        await tool.StartProcessesAsync().ConfigureAwait(false);
        foreach (var cell in cells)
            await tool.SucceedAsync(tool.CreateArguments(cell, $"--server={tool.OtherServer}")).ConfigureAwait(false);
        await tool.StopProcessesAsync().ConfigureAwait(false);
    }

    private static async Task StopWhenRetiredAsync(CellTool tool)
    {
        for (var step = 1; await tool.StatusAsync("cell-a").ConfigureAwait(false) != "retired"; step++)
            Assert.True(await tool.StopAtAsync(step, "cell:retire", "cell-a").ConfigureAwait(false));
    }

    private static Task<string> CanLoginAsync(CellTool tool, string login) => tool.OneAsync($"select rolcanlogin from pg_roles where rolname = '{login}'");
}
