using Larasharp.Tests.Support.Http;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Cells;

public sealed class CellCreateTests
{
    private static readonly string[] CellA = ["cell-a"];

    [DatabaseFact]
    public Task ANewCellIsOpenAndComplete() => CellTool.RunAsync(CellA, async tool =>
    {
        await tool.StartProcessesAsync().ConfigureAwait(false);
        var before = await tool.OneAsync("select revision from framework.cell_routing").ConfigureAwait(false);

        var output = await tool.SucceedAsync(tool.CreateArguments("cell-a", $"--server={tool.OtherServer.ToUpperInvariant()}")).ConfigureAwait(false);

        var login = Assert.Single(await tool.ListLoginsAsync().ConfigureAwait(false));
        Assert.Equal(
            $"active 1.4 1.4.0 http://cell-a:8080 {tool.OtherServer} {login} send-mail",
            await tool.OneAsync("select status, version_line, version, api_url, database_server, database_login, description -> 'jobs' ->> 0 from framework.cells").ConfigureAwait(false));
        Assert.NotEqual(before, await tool.OneAsync("select revision from framework.cell_routing").ConfigureAwait(false));
        Assert.Contains($"DB_USERNAME={login}", output, StringComparison.Ordinal);
        Assert.DoesNotContain(tool.Password, output, StringComparison.Ordinal);
        Assert.DoesNotContain("SCRAM", output, StringComparison.Ordinal);
        Assert.Equal([login], await CellApp.QueryAsync("select current_user", tool.ConnectionOf(login)).ConfigureAwait(false));

        Assert.Contains("nothing is left to do", await tool.SucceedAsync(tool.CreateArguments("cell-a", $"--server={tool.OtherServer}")).ConfigureAwait(false), StringComparison.Ordinal);
        var other = await tool.FailAsync(tool.CreateArguments("cell-a")).ConfigureAwait(false);
        Assert.Contains("already exists with other values", other, StringComparison.Ordinal);
        Assert.Equal(["done", "done", "failed"], await tool.App.ExecuteAsync("select status from framework.operations order by id").ConfigureAwait(false));
    });

    /// <summary>Tenants move between cells, and a router finds a cell by its address.</summary>
    [DatabaseFact]
    public Task ANewCellKnowsTheKeysOfTheOthersAndHasItsOwnAddress() => CellTool.RunAsync(["cell-a", "cell-b"], async tool =>
    {
        await tool.StartProcessesAsync().ConfigureAwait(false);
        string[] first = [.. tool.CreateArguments("cell-a").Where(static argument => !argument.StartsWith("--url", StringComparison.Ordinal))];
        await tool.SucceedAsync([.. first, "--url=HTTP://Cell-A:80/"]).ConfigureAwait(false);
        Assert.Equal("http://cell-a", await tool.OneAsync("select api_url from framework.cells").ConfigureAwait(false));
        await tool.App.ExecuteAsync("""update framework.cells set api_url = 'http://CELL-B:8080/', description = description || '{"keys":{"APP_KEY":["new","old"]}}'""").ConfigureAwait(false);
        Assert.Contains("nothing is left to do", await tool.SucceedAsync([.. first, "--url=http://cell-b:8080"]).ConfigureAwait(false), StringComparison.Ordinal);

        var output = await tool.FailAsync(tool.CreateArguments("cell-b")).ConfigureAwait(false);

        Assert.Contains("The address http://cell-b:8080 belongs to cell 'cell-a'.", output, StringComparison.Ordinal);
        Assert.Contains("Cell 'cell-b' does not know the key with which cell 'cell-a' writes for APP_KEY.", output, StringComparison.Ordinal);
        Assert.Equal("cell-a", await tool.OneAsync("select name from framework.cells").ConfigureAwait(false));
    });

    /// <summary>The name of the central server is not a second server.</summary>
    [DatabaseFact]
    public Task TheCentralServerHasOnlyOneName() => CellTool.RunAsync(CellA, async tool =>
    {
        await tool.StartProcessesAsync().ConfigureAwait(false);
        var server = new NpgsqlConnectionStringBuilder(tool.App.Workspace.Postgres);

        await tool.SucceedAsync(tool.CreateArguments("cell-a", $"--server={server.Host}:{server.Port}")).ConfigureAwait(false);

        Assert.Equal("null", await tool.OneAsync("select database_server from framework.cells").ConfigureAwait(false));
    });

    [DatabaseFact]
    public Task TheFirstCellNeedsAnEndOfUnnamedProcesses() => CellTool.RunAsync(CellA, async tool =>
    {
        await tool.StartProcessesAsync().ConfigureAwait(false);
        var arguments = tool.CreateArguments("cell-a").Where(static argument => argument != "--unnamed-stopped").ToArray();
        var process = new NpgsqlConnection(tool.App.Workspace.Postgres + ";Pooling=false;Application Name=old-worker");
        await using (process.ConfigureAwait(false))
        {
            await process.OpenAsync(CellApp.Token).ConfigureAwait(false);
            var output = await tool.FailAsync(arguments).ConfigureAwait(false);
            Assert.Contains("(old-worker)", output, StringComparison.Ordinal);
            Assert.Contains("--unnamed-stopped", output, StringComparison.Ordinal);
            Assert.DoesNotContain("larasharp-control", output, StringComparison.Ordinal);
            Assert.Empty(await tool.App.ExecuteAsync("select 1 from framework.cells").ConfigureAwait(false));
            Assert.Equal("failed", await tool.OneAsync("select status from framework.operations").ConfigureAwait(false));
        }

        var central = new NpgsqlConnection(tool.App.Workspace.Postgres);
        await using var lifetime = central.ConfigureAwait(false);
        NpgsqlConnection.ClearPool(central);
        await tool.SucceedAsync(arguments).ConfigureAwait(false);
    });

    /// <summary>The first cell ends every process without a cell, and nothing brings a tenant into a cell. A closed tenant has nothing to lose.</summary>
    [DatabaseFact]
    public Task TheFirstCellMustNotLeaveATenantBehind() => CellTool.RunAsync(CellA, async tool =>
    {
        await tool.App.Workspace.CreateTenantsAsync("aa", "bb", "cc").ConfigureAwait(false);
        await tool.App.ExecuteAsync("update framework.tenants set status = 'paused' where code = 'bb'; update framework.tenants set status = 'closed' where code = 'cc'").ConfigureAwait(false);
        await tool.StartProcessesAsync().ConfigureAwait(false);

        var output = await tool.FailAsync(tool.CreateArguments("cell-a")).ConfigureAwait(false);

        Assert.Contains("Tenants without a cell: 2.", output, StringComparison.Ordinal);
        Assert.Contains("503", output, StringComparison.Ordinal);
        Assert.Contains("Nothing was changed.", output, StringComparison.Ordinal);
        Assert.Empty(await tool.App.ExecuteAsync("select 1 from framework.cells").ConfigureAwait(false));
        Assert.Empty(await tool.ListLoginsAsync().ConfigureAwait(false));
        Assert.Equal("failed", await tool.OperationStatusAsync().ConfigureAwait(false));

        await tool.App.ExecuteAsync("update framework.tenants set status = 'closed'").ConfigureAwait(false);
        await tool.SucceedAsync(tool.CreateArguments("cell-a")).ConfigureAwait(false);
    });

    [DatabaseTheory]
    [InlineData("cell-b", "--url=http://cell-b", "CONTROL_CELL_CELL_B_PASSWORD")]
    [InlineData("cell-a", "--url=http://user:topsecret@cell-a", "address of a cell")]
    [InlineData("cell-a", "--server=postgresql://user:topsecret@east:5432", "database server looks like")]
    [InlineData("cell-a", "--server=east.internal:5432", "no login for the PostgreSQL server 'east.internal:5432'")]
    [InlineData("cell-a", "--description=missing.json", "cannot read the file 'missing.json'")]
    [InlineData("cell-a", "--url=", "Set --url")]
    [InlineData("Cell", "--url=http://cell", "The name of a cell")]
    public Task WrongSettingsChangeNothing(string cell, string option, string expected) => CellTool.RunAsync(CellA, async tool =>
    {
        var name = option.Split('=')[0];
        string[] arguments = [.. tool.CreateArguments(cell).Where(argument => !argument.StartsWith(name + "=", StringComparison.Ordinal)), option];

        var output = await tool.FailAsync(arguments).ConfigureAwait(false);

        Assert.Contains(expected, output, StringComparison.Ordinal);
        Assert.DoesNotContain("topsecret", output, StringComparison.Ordinal);
        Assert.Empty(await tool.App.ExecuteAsync("select 1 from framework.cells").ConfigureAwait(false));
        Assert.Empty(await tool.App.ExecuteAsync("select 1 from framework.operations where status <> 'failed' or input::text like '%topsecret%'").ConfigureAwait(false));
    });

    /// <summary>The first cell stops every process without a cell, so only a later one leaves nothing closed when its processes do not start.</summary>
    [DatabaseFact]
    public async Task ACellWithoutProcessesStaysClosed()
    {
        var time = new ManualTimeModule();
        await CellTool.RunAsync(["cell-a", "cell-b"], async tool =>
        {
            var first = await TimeOutAsync(tool, time.Clock, "cell-a").ConfigureAwait(false);
            Assert.Contains("answered in 5 minutes for: serve, queue, schedule", first, StringComparison.Ordinal);
            Assert.Equal("creating", await tool.StatusAsync("cell-a").ConfigureAwait(false));
            Assert.Equal("broken", await tool.OneAsync("select status from framework.operations").ConfigureAwait(false));

            await tool.StartProcessesAsync().ConfigureAwait(false);
            await tool.App.ExecuteAsync("""
                insert into framework.cell_instances (id, cell_id, role, host, version, state)
                select gen_random_uuid(), id, role, 'host-1', '1.4.0', 'running' from framework.cells, unnest(array['serve', 'queue', 'schedule']) as role
                """).ConfigureAwait(false);
            await tool.SucceedAsync(tool.CreateArguments("cell-a")).ConfigureAwait(false);
            Assert.Equal("done", await tool.OneAsync("select status from framework.operations").ConfigureAwait(false));

            await tool.App.ExecuteAsync("drop trigger start_processes on framework.cells").ConfigureAwait(false);
            await TimeOutAsync(tool, time.Clock, "cell-b").ConfigureAwait(false);
            Assert.Equal(["done", "failed"], await tool.App.ExecuteAsync("select status from framework.operations order by id").ConfigureAwait(false));
            await tool.SucceedAsync("cell:retire", "cell-b").ConfigureAwait(false);
            Assert.Equal(["cell-a"], await tool.App.ExecuteAsync("select name from framework.cells").ConfigureAwait(false));
            Assert.Single(await tool.ListLoginsAsync().ConfigureAwait(false));
        }, time).ConfigureAwait(false);
    }

    /// <summary>Starting processes of another version, stopping ones, and silent ones do not count.</summary>
    private static async Task<string> TimeOutAsync(CellTool tool, ManualTime clock, string cell)
    {
        var work = tool.FailAsync(tool.CreateArguments(cell));
        await CellApp.WaitAsync(async () => (await tool.App.ExecuteAsync($"select 1 from framework.operations where status = 'running' and step like 'wait%{cell}%'").ConfigureAwait(false)).Length == 1).ConfigureAwait(false);
        await tool.App.ExecuteAsync($"""
            insert into framework.cell_instances (id, cell_id, role, host, version, state, heartbeat_at)
            select gen_random_uuid(), id, 'serve', 'host-1', version, state, now() - silence
            from framework.cells, (values ('1.3.0', 'running', interval '0'), ('1.4.0', 'stopping', interval '0'), ('1.4.0', 'running', interval '1 minute')) as wrong (version, state, silence)
            where name = '{cell}'
            """.Replace("id, 'serve', 'host-1', version", "id, 'serve', 'host-1', wrong.version", StringComparison.Ordinal)).ConfigureAwait(false);
        await CellApp.WaitAsync(() =>
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            return Task.FromResult(work.IsCompleted);
        }).ConfigureAwait(false);
        await tool.StopProcessesAsync().ConfigureAwait(false);
        return await work.ConfigureAwait(false);
    }
}
