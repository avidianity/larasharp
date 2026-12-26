using Larasharp.Framework.Tenancy.Processes;
using Larasharp.Tests.Integration.Releases;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Deploys;

[Trait("Category", "Integration")]
public sealed class CellSwitchTests
{
    private const string Back = "'cell:switch cell-a --version=1.0.0 --url=http://cell-a'";

    /// <summary>A real control process dies before each step, and the next one goes on from there.</summary>
    [DatabaseFact]
    public Task ASwitchContinuesAfterEveryDeath() => DeployTool.RunAsync(async tool =>
    {
        var url = await StartAsync(tool).ConfigureAwait(false);
        await tool.FollowAsync().ConfigureAwait(false);
        string[] command = tool.SwitchArguments(url);

        await tool.Cell.KillAsync("wait for version", command).ConfigureAwait(false);
        await tool.AssertUnchangedAsync().ConfigureAwait(false);
        var id = await tool.Cell.OperationAsync("running").ConfigureAwait(false);
        await tool.Cell.KillAsync("send the requests", "operation:retry", id).ConfigureAwait(false);
        await tool.AssertUnchangedAsync().ConfigureAwait(false);
        await tool.SucceedAsync("operation:cancel", id).ConfigureAwait(false);
        await tool.AssertUnchangedAsync().ConfigureAwait(false);

        await tool.Cell.KillAsync("wait for the routers", command).ConfigureAwait(false);
        Assert.Equal((DeployTool.NewVersion, url), await tool.CellAsync().ConfigureAwait(false));
        await tool.Cell.KillAsync("let the last", command).ConfigureAwait(false);
        await tool.Cell.KillAsync("end", "operation:retry", id).ConfigureAwait(false);

        var output = await tool.FailAsync("operation:cancel", id).ConfigureAwait(false);
        Assert.Contains($"there is no way back. Finish this operation with 'operation:retry {id}'", output, StringComparison.Ordinal);
        output = await tool.SucceedAsync("operation:retry", id).ConfigureAwait(false);
        Assert.Contains($"All routers use {url}. The processes of version 1.0.0 at http://cell-a may stop now.", output, StringComparison.Ordinal);
        Assert.Contains(Back, output, StringComparison.Ordinal);
        Assert.Equal("done", await tool.OperationStatusAsync().ConfigureAwait(false));
        Assert.Equal((DeployTool.NewVersion, url), await tool.CellAsync().ConfigureAwait(false));
    });

    [DatabaseFact]
    public Task ARouterThatDoesNotFollowKeepsTheOldProcesses() => DeployTool.RunAsync(async tool =>
    {
        var url = await StartAsync(tool).ConfigureAwait(false);

        var output = await tool.FailAsync(tool.SwitchArguments(url)).ConfigureAwait(false);

        Assert.Contains("(router on router-1)", output, StringComparison.Ordinal);
        Assert.Contains("Do not stop the processes of version 1.0.0 at http://cell-a.", output, StringComparison.Ordinal);
        Assert.DoesNotContain("may stop now", output, StringComparison.Ordinal);
        Assert.Equal("failed", await tool.OperationStatusAsync().ConfigureAwait(false));
        Assert.Equal((DeployTool.NewVersion, url), await tool.CellAsync().ConfigureAwait(false));

        await tool.FollowAsync().ConfigureAwait(false);
        Assert.Contains("may stop now", await tool.SucceedAsync(tool.SwitchArguments(url)).ConfigureAwait(false), StringComparison.Ordinal);
    });

    [DatabaseFact]
    public Task TheOutputTellsHowToSwitchBack() => DeployTool.RunAsync(async tool =>
    {
        var oldUrl = await tool.ListenAsync(DeployTool.OldVersion).ConfigureAwait(false);
        await tool.App.ExecuteAsync($"update framework.cells set api_url = '{oldUrl}'").ConfigureAwait(false);
        var url = await StartAsync(tool).ConfigureAwait(false);
        await tool.FollowAsync().ConfigureAwait(false);

        var output = await tool.SucceedAsync(tool.SwitchArguments(url)).ConfigureAwait(false);
        Assert.Contains($"'cell:switch cell-a --version={DeployTool.OldVersion} --url={oldUrl}'", output, StringComparison.Ordinal);
        Assert.Contains($"The processes of version {DeployTool.OldVersion} at {oldUrl} may stop now.", output, StringComparison.Ordinal);
        Assert.Contains("No 'queue' process of version 1.0.1 runs", output, StringComparison.Ordinal);
        Assert.Equal(["1.0.1"], await tool.App.ExecuteAsync("select description ->> 'version' from framework.cells").ConfigureAwait(false));

        await tool.StartAsync("serve", DeployTool.OldVersion).ConfigureAwait(false);
        await tool.DescribeAsync(DeployTool.OldVersion).ConfigureAwait(false);
        await tool.SucceedAsync(tool.SwitchArguments(oldUrl, DeployTool.OldVersion)).ConfigureAwait(false);
        Assert.Equal((DeployTool.OldVersion, oldUrl), await tool.CellAsync().ConfigureAwait(false));
    });

    /// <summary>Each case waits for its whole limit and changes nothing.</summary>
    [DatabaseFact]
    public Task AVersionThatIsNotReadyGetsNoRequests() => DeployTool.RunAsync(async tool =>
    {
        var url = await tool.ListenAsync(DeployTool.NewVersion).ConfigureAwait(false);
        await tool.StartAsync("serve", DeployTool.OldVersion).ConfigureAwait(false);
        await tool.StartAsync("queue", DeployTool.NewVersion).ConfigureAwait(false);
        await tool.StartAsync("serve", DeployTool.NewVersion, silentSeconds: (int)ProcessRow.SilentAfter.TotalSeconds + 5).ConfigureAwait(false);
        await tool.StartAsync("serve", DeployTool.NewVersion, state: "stopping").ConfigureAwait(false);
        await RefusedAsync(url, "No 'serve' process of version 1.0.1 runs in this cell.").ConfigureAwait(false);

        await tool.StartAsync("serve", DeployTool.NewVersion).ConfigureAwait(false);
        await RefusedAsync("http://127.0.0.1:1", "The address http://127.0.0.1:1 does not answer.").ConfigureAwait(false);
        var old = await tool.ListenAsync(DeployTool.OldVersion).ConfigureAwait(false);
        await RefusedAsync(old, $"The address {old} answers with version 1.0.0, and not with version 1.0.1.").ConfigureAwait(false);
        var proxy = await tool.ListenAsync(version: null, status: 503).ConfigureAwait(false);
        await RefusedAsync(proxy, "answers with status 503.").ConfigureAwait(false);
        await RefusedAsync(await tool.ListenAsync(DeployTool.NewVersion, status: 500).ConfigureAwait(false), "answers with status 500.").ConfigureAwait(false);
        var stranger = await tool.ListenAsync("7.7.7").ConfigureAwait(false);
        await RefusedAsync(stranger, $"The address {stranger} answers with version 7.7.7, and not with version 1.0.1.").ConfigureAwait(false);

        await tool.DescribeAsync(DeployTool.NewVersion, static json => json["jobs"]!.AsArray().Add((JsonNode)"new-job")).ConfigureAwait(false);
        await tool.StartAsync("queue", DeployTool.OldVersion).ConfigureAwait(false);
        await RefusedAsync(url, "An old worker would fail the new jobs new-job. Stop it first: Process ").ConfigureAwait(false);

        async Task RefusedAsync(string address, string message)
        {
            var output = await tool.FailAsync(tool.SwitchArguments(address)).ConfigureAwait(false);
            Assert.Contains(message, output, StringComparison.Ordinal);
            Assert.Contains("The cell did not change, and version 1.0.0 at http://cell-a still gets its requests.", output, StringComparison.Ordinal);
            await tool.AssertUnchangedAsync().ConfigureAwait(false);
        }
    });

    [DatabaseFact]
    public Task AWrongCellOrAddressIsRefusedAtOnce() => DeployTool.RunAsync(async tool =>
    {
        await tool.App.AddCellAsync("cell-b").ConfigureAwait(false);
        await RefusedAsync("http://cell-b", "The address http://cell-b belongs to cell 'cell-b'.").ConfigureAwait(false);
        await RefusedAsync("HTTP://Cell-B:80/", "The address http://cell-b belongs to cell 'cell-b'.").ConfigureAwait(false);
        await tool.App.ExecuteAsync("update framework.cells set api_url = 'http://CELL-B:80/' where name = 'cell-b'").ConfigureAwait(false);
        await RefusedAsync("http://cell-b", "The address http://cell-b belongs to cell 'cell-b'.").ConfigureAwait(false);
        await RefusedAsync("http://cell-a", "Version 1.0.0 already uses the address http://cell-a.").ConfigureAwait(false);
        await RefusedAsync("http://user:topsecret@cell-a", "The address of a cell looks like").ConfigureAwait(false);
        await RefusedAsync("http://new", "The description is of version 1.0.1, and not of version 1.0.2.", "1.0.2").ConfigureAwait(false);
        await tool.DescribeAsync("1.1.0").ConfigureAwait(false);
        await RefusedAsync("http://new", "belongs to the line 1.1", "1.1.0").ConfigureAwait(false);
        await tool.DescribeAsync(DeployTool.NewVersion).ConfigureAwait(false);
        await tool.App.ExecuteAsync("update framework.cells set status = 'retired' where name = 'cell-a'").ConfigureAwait(false);
        await RefusedAsync("http://new", "Cell 'cell-a' is retired.").ConfigureAwait(false);

        async Task RefusedAsync(string address, string message, string version = DeployTool.NewVersion)
        {
            var output = await tool.FailAsync(tool.SwitchArguments(address, version)).ConfigureAwait(false);
            Assert.Contains(message, output, StringComparison.Ordinal);
            Assert.DoesNotContain("topsecret", output, StringComparison.Ordinal);
            await tool.AssertUnchangedAsync().ConfigureAwait(false);
        }
    });

    /// <summary>Starts the new web process and a router that follows no change.</summary>
    private static async Task<string> StartAsync(DeployTool tool)
    {
        await tool.StartAsync("serve", DeployTool.NewVersion).ConfigureAwait(false);
        await tool.StartAsync("router", "1").ConfigureAwait(false);
        return await tool.ListenAsync(DeployTool.NewVersion).ConfigureAwait(false);
    }
}
