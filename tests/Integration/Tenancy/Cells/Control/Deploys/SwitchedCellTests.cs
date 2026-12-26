using Larasharp.Framework.Console;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Deploys;

/// <summary>What <c>cell:switch</c> does and says when the cell already uses the new version.</summary>
[Trait("Category", "Integration")]
public sealed class SwitchedCellTests
{
    private const string MayStop = "may stop now";
    private const string Back = "'cell:switch cell-a --version=1.0.0 --url=http://cell-a'";

    /// <summary>The only processes of the cell are the present ones, so nobody may stop them.</summary>
    [DatabaseTheory]
    [InlineData("")]
    [InlineData("/")]
    public Task ASwitchToThePresentVersionChangesNothing(string end) => DeployTool.RunAsync(async tool =>
    {
        var url = await tool.StartNewAsync().ConfigureAwait(false);
        await tool.App.ExecuteAsync($"update framework.cells set version = '1.0.1', api_url = '{url}/'").ConfigureAwait(false);
        await tool.StoreAsync(await tool.DescribeAsync(DeployTool.NewVersion).ConfigureAwait(false)).ConfigureAwait(false);
        const string State = "select cells::text from framework.cells union all select revision::text from framework.cell_routing union all select id::text from framework.operations";
        var before = await tool.App.ExecuteAsync(State).ConfigureAwait(false);

        var output = await tool.SucceedAsync(tool.SwitchArguments(url + end)).ConfigureAwait(false);

        Assert.Contains($"Cell 'cell-a' already uses version 1.0.1 at {url}, so nothing changed.", output, StringComparison.Ordinal);
        Assert.DoesNotContain("may stop", output, StringComparison.Ordinal);
        Assert.Equal(before, await tool.App.ExecuteAsync(State).ConfigureAwait(false));
    });

    [DatabaseFact]
    public Task TheCellGetsTheNormalFormOfTheAddress() => DeployTool.RunAsync(async tool =>
    {
        var url = await tool.StartNewAsync().ConfigureAwait(false);

        await tool.SucceedAsync(tool.SwitchArguments($"HTTP{url[4..]}/")).ConfigureAwait(false);

        Assert.Equal((DeployTool.NewVersion, url), await tool.CellAsync().ConfigureAwait(false));
        Assert.Contains("so nothing changed", await tool.SucceedAsync(tool.SwitchArguments(url)).ConfigureAwait(false), StringComparison.Ordinal);
    });

    /// <summary>The old processes are the only ones that can still answer, so the operator must keep them.</summary>
    [DatabaseTheory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ANewProcessThatDiesDuringTheLastWaitKeepsTheOldOnes(bool isAddress) => DeployTool.RunAsync(async tool =>
    {
        var url = await tool.StartNewAsync().ConfigureAwait(false);

        var (code, output) = await tool.InterruptAsync(
            "let the last",
            () => isAddress ? tool.StopAsync(url) : tool.App.ExecuteAsync("delete from framework.cell_instances where role = 'serve'"),
            tool.SwitchArguments(url)).ConfigureAwait(false);

        Assert.True(code == CommandExitCodes.Failure, output);
        AssertKeepsOldProcesses(output, isAddress ? $"The address {url} does not answer." : "No 'serve' process of version 1.0.1 runs in this cell.");
        Assert.Equal("failed", await tool.OperationStatusAsync().ConfigureAwait(false));
    });

    /// <summary>The first run changed the cell, so a later message must not say that the old version gets the requests.</summary>
    [DatabaseFact]
    public Task ARepeatAfterTheSwitchTellsTheRealState() => DeployTool.RunAsync(async tool =>
    {
        var url = await tool.StartNewAsync().ConfigureAwait(false);
        var command = tool.SwitchArguments(url);
        await tool.InterruptAsync("let the last", () => tool.App.ExecuteAsync("delete from framework.cell_instances where role = 'serve'"), command).ConfigureAwait(false);

        AssertKeepsOldProcesses(await tool.FailAsync(command).ConfigureAwait(false), "No 'serve' process of version 1.0.1 runs in this cell.");

        await tool.StartAsync("serve", DeployTool.NewVersion).ConfigureAwait(false);
        var output = await tool.SucceedAsync(command).ConfigureAwait(false);
        Assert.Contains(Back, output, StringComparison.Ordinal);
        Assert.Contains($"The processes of version 1.0.0 at http://cell-a {MayStop}.", output, StringComparison.Ordinal);
        Assert.Equal("done", await tool.OperationStatusAsync().ConfigureAwait(false));
    });

    /// <summary>Without this, a script would take the switch for finished while a router still uses the old address.</summary>
    [DatabaseFact]
    public Task ARepeatWithAnotherDescriptionIsRefused() => DeployTool.RunAsync(async tool =>
    {
        var url = await tool.StartNewAsync().ConfigureAwait(false);
        await tool.InterruptAsync(
            "let the last", () => tool.App.ExecuteAsync("delete from framework.cell_instances where role = 'serve'"), tool.SwitchArguments(url)).ConfigureAwait(false);
        await tool.StartAsync("serve", DeployTool.NewVersion).ConfigureAwait(false);
        await tool.DescribeAsync(DeployTool.NewVersion, static json => json["jobs"]!.AsArray().Add((JsonNode)"new-job")).ConfigureAwait(false);

        var output = await tool.FailAsync(tool.SwitchArguments(url)).ConfigureAwait(false);

        Assert.Contains($"already uses version 1.0.1 at {url}, but with another description, so nothing changed.", output, StringComparison.Ordinal);
        Assert.DoesNotContain(MayStop, output, StringComparison.Ordinal);
        Assert.Equal("failed", await tool.OperationStatusAsync().ConfigureAwait(false));

        await tool.DescribeAsync(DeployTool.NewVersion).ConfigureAwait(false);
        Assert.Contains(MayStop, await tool.SucceedAsync(tool.SwitchArguments(url)).ConfigureAwait(false), StringComparison.Ordinal);
    });

    /// <summary>A retry keeps its old id, so the newest id is not always the switch that must be finished.</summary>
    [DatabaseFact]
    public Task ARepeatFinishesTheSwitchThatRanLast() => DeployTool.RunAsync(async tool =>
    {
        var url = await tool.StartNewAsync().ConfigureAwait(false);
        var command = tool.SwitchArguments(url);
        const string Stop = "delete from framework.cell_instances where role = 'serve'";
        await tool.App.ExecuteAsync(Stop).ConfigureAwait(false);
        await tool.FailAsync(command).ConfigureAwait(false);
        var id = await tool.Cell.OperationAsync("failed").ConfigureAwait(false);
        await tool.StartAsync("serve", DeployTool.NewVersion).ConfigureAwait(false);
        await tool.App.ExecuteAsync("update framework.cells set api_url = 'http://other'").ConfigureAwait(false);
        await tool.SucceedAsync(command).ConfigureAwait(false);
        await tool.App.ExecuteAsync("update framework.cells set version = '1.0.0', api_url = 'http://cell-a'").ConfigureAwait(false);
        await tool.InterruptAsync("let the last", () => tool.App.ExecuteAsync(Stop), command).ConfigureAwait(false);
        Assert.Equal(id, await tool.Cell.OperationAsync("failed").ConfigureAwait(false));

        AssertKeepsOldProcesses(await tool.FailAsync(command).ConfigureAwait(false), "No 'serve' process of version 1.0.1 runs in this cell.");
    });

    /// <summary>Another switch can finish before the retry of a failed one, and then its old version is not the one that runs.</summary>
    [DatabaseFact]
    public Task ARetryAfterAnotherSwitchIsRefused() => DeployTool.RunAsync(async tool =>
    {
        var url = await tool.StartNewAsync().ConfigureAwait(false);
        await tool.FailAsync(tool.SwitchArguments("http://127.0.0.1:1")).ConfigureAwait(false);
        var id = await tool.Cell.OperationAsync("failed").ConfigureAwait(false);
        await tool.SucceedAsync(tool.SwitchArguments(url)).ConfigureAwait(false);

        var output = await tool.FailAsync("operation:retry", id).ConfigureAwait(false);

        Assert.Contains($"Cell 'cell-a' uses version 1.0.1 at {url} now, and not version 1.0.0 at http://cell-a", output, StringComparison.Ordinal);
        Assert.Equal((DeployTool.NewVersion, url), await tool.CellAsync().ConfigureAwait(false));
    });

    /// <summary>A router can have sent a request to the old address just before it confirmed the new one.</summary>
    [DatabaseFact]
    public Task TheLastRequestsHaveFiveSeconds() => DeployTool.RunAsync(async tool =>
    {
        var url = await tool.StartNewAsync().ConfigureAwait(false);
        var work = tool.Cell.Control.RunAsync(tool.SwitchArguments(url));
        await CellApp.WaitAsync(async () =>
            (await tool.App.ExecuteAsync("select 1 from framework.operations where step like 'let the last%'").ConfigureAwait(false)).Length == 1 || work.IsCompleted).ConfigureAwait(false);
        await Task.Delay(TimeSpan.FromSeconds(1), CellApp.Token).ConfigureAwait(false);

        tool.Clock.Advance(TimeSpan.FromSeconds(4.9));
        await Task.Delay(TimeSpan.FromSeconds(1), CellApp.Token).ConfigureAwait(false);
        Assert.False(work.IsCompleted);

        var (code, output) = await tool.FinishAsync(work).ConfigureAwait(false);
        Assert.True(code == CommandExitCodes.Success, output);
    });

    /// <summary>An application can remove the header, so the command cannot tell which version answers.</summary>
    [DatabaseFact]
    public Task AnAnswerWithoutAVersionIsOnlyAWarning() => DeployTool.RunAsync(async tool =>
    {
        await tool.StartNewAsync().ConfigureAwait(false);
        var url = await tool.ListenAsync(version: null).ConfigureAwait(false);

        var output = await tool.SucceedAsync(tool.SwitchArguments(url)).ConfigureAwait(false);

        Assert.Contains($"The address {url} does not name its version", output, StringComparison.Ordinal);
    });

    private static void AssertKeepsOldProcesses(string output, string problem)
    {
        Assert.Contains(problem, output, StringComparison.Ordinal);
        Assert.Contains("Do not stop the processes of version 1.0.0 at http://cell-a.", output, StringComparison.Ordinal);
        Assert.Contains($"To switch back, run {Back}", output, StringComparison.Ordinal);
        Assert.DoesNotContain(MayStop, output, StringComparison.Ordinal);
        Assert.DoesNotContain("The cell did not change", output, StringComparison.Ordinal);
    }
}
