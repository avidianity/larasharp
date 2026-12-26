using Larasharp.Framework.Console;
using Larasharp.Framework.Tenancy.Deploys;
using Larasharp.Framework.Tenancy.Descriptions;
using Larasharp.Tests.Support.Http;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Deploys;

/// <summary>Cell <c>cell-a</c> with version 1.0.0 of the application, and the commands that bring version 1.0.1 to it.</summary>
internal sealed class DeployTool(ControlledCell cell, ManualTime clock) : IAsyncDisposable
{
    internal const string OldVersion = "1.0.0";
    internal const string NewVersion = "1.0.1";
    private const string OldUrl = "http://cell-a";
    private readonly List<WebApplication> addresses = [];

    internal ControlledCell Cell => cell;

    internal CellApp App => cell.App;

    private string DescriptionFile => App.Workspace.PathOf("cell.json");

    internal static Task RunAsync(Func<DeployTool, Task> test)
    {
        var time = new ManualTimeModule();
        return ControlledCell.RunAsync(async cell =>
        {
            var tool = new DeployTool(cell, time.Clock);
            await using var lifetime = tool.ConfigureAwait(false);
            await tool.StoreAsync(await tool.DescribeAsync(OldVersion).ConfigureAwait(false)).ConfigureAwait(false);
            await tool.DescribeAsync(NewVersion).ConfigureAwait(false);
            await test(tool).ConfigureAwait(false);
        }, new DeploysPart(), time);
    }

    /// <summary>Writes the output of the real <c>cell:describe</c> to a file, with another version and the given changes.</summary>
    internal async Task<string> DescribeAsync(string version, Action<JsonNode>? change = null)
    {
        var json = JsonNode.Parse(await App.Workspace.RunAsync("cell:describe").ConfigureAwait(false))!;
        json["version"] = version;
        change?.Invoke(json);
        await File.WriteAllTextAsync(DescriptionFile, json.ToJsonString(), CellApp.Token).ConfigureAwait(false);
        return json.ToJsonString();
    }

    /// <summary>Makes a description the one of the running version.</summary>
    internal Task StoreAsync(string json, string name = "cell-a") => App.ExecuteAsync(
        $"update framework.cells set description = $json${ApplicationDescription.Parse(json).WriteWithoutSql()}$json$ where name = '{name}'");

    /// <summary>Adds a migration file to the new version.</summary>
    internal Task AddMigrationAsync(string kind, string name, string sql)
    {
        string[] folder = kind == "tenant" ? ["database", "tenant", "migrations", "pgsql"] : ["database", "migrations", "pgsql"];
        return File.WriteAllTextAsync(App.Workspace.PathOf([.. folder, $"{name}.sql"]), sql, CellApp.Token);
    }

    /// <summary>Starts an address that answers every request like an application of a version.</summary>
    internal async Task<string> ListenAsync(string? version, int status = 404)
    {
        var builder = WebApplication.CreateSlimBuilder(["--urls", "http://127.0.0.1:0", "--Logging:Console:LogLevel:Default=None"]);
        var web = builder.Build();
        web.Run(context =>
        {
            context.Response.StatusCode = status;
            if (version is not null)
                context.Response.Headers["Larasharp-Version"] = version;
            return Task.CompletedTask;
        });
        addresses.Add(web);
        await web.StartAsync(CellApp.Token).ConfigureAwait(false);
        return web.Urls.Single();
    }

    /// <summary>Adds the row of a process, whose last heartbeat is some seconds ago.</summary>
    internal Task StartAsync(string role, string version, int silentSeconds = 0, string state = "running") => App.ExecuteAsync($"""
        insert into framework.cell_instances (id, cell_id, role, host, version, state, heartbeat_at)
        values (
            gen_random_uuid(), case when '{role}' <> 'router' then (select id from framework.cells where name = 'cell-a') end, '{role}', '{role}-{version}', '{version}', '{state}',
            now() + {(silentSeconds == 0 ? "interval '1 hour'" : $"interval '-{silentSeconds} seconds'")})
        """);

    /// <summary>Lets every router of the test follow each change at once, as a real one does within a second.</summary>
    internal Task FollowAsync() => App.ExecuteAsync("""
        create or replace function framework.follow() returns trigger language plpgsql as $$
        begin
            update framework.cell_instances set seen_revision = new.revision where role = 'router';
            return null;
        end $$;
        create or replace trigger follow after update on framework.cell_routing for each row execute function framework.follow()
        """);

    internal string[] SwitchArguments(string url, string version = NewVersion) =>
        ["cell:switch", "cell-a", $"--version={version}", $"--url={url}", $"--description={DescriptionFile}"];

    internal Task<string> CheckAsync(int expected) => RunAsync(expected, "cell:check", "cell-a", $"--description={DescriptionFile}");

    /// <summary>Runs a command whose waits sleep on the clock of the test, and which must end with the given code.</summary>
    internal async Task<string> RunAsync(int expected, params string[] command)
    {
        var work = cell.Control.RunAsync(command);
        await CellApp.WaitAsync(() =>
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            return Task.FromResult(work.IsCompleted);
        }).ConfigureAwait(false);
        var (code, output) = await work.ConfigureAwait(false);
        Assert.True(code == expected, output);
        return output;
    }

    internal Task<string> SucceedAsync(params string[] command) => RunAsync(CommandExitCodes.Success, command);

    internal Task<string> FailAsync(params string[] command) => RunAsync(CommandExitCodes.Failure, command);

    internal async Task<(string Version, string Url)> CellAsync()
    {
        var values = (await App.ExecuteAsync("select version, api_url from framework.cells where name = 'cell-a'").ConfigureAwait(false)).Single().Split(' ');
        return (values[0], values[1]);
    }

    internal async Task AssertUnchangedAsync() => Assert.Equal((OldVersion, OldUrl), await CellAsync().ConfigureAwait(false));

    internal async Task<string> OperationStatusAsync() =>
        (await App.ExecuteAsync("select status from framework.operations where action = 'cell.switch'").ConfigureAwait(false)).Single();

    public async ValueTask DisposeAsync()
    {
        foreach (var address in addresses)
            await address.DisposeAsync().ConfigureAwait(false);
    }
}
