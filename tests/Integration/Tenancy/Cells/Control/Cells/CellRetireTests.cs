using Npgsql;
using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Cells;

public sealed class CellRetireTests
{
    [DatabaseFact]
    public Task ACellEndsOnlyWhenItIsEmpty() => CellTool.RunAsync(["cell-a", "cell-b"], async tool =>
    {
        await tool.App.Workspace.CreateTenantsAsync("aa").ConfigureAwait(false);
        await tool.StartProcessesAsync().ConfigureAwait(false);
        await tool.SucceedAsync(tool.CreateArguments("cell-a")).ConfigureAwait(false);
        await tool.SucceedAsync(tool.CreateArguments("cell-b")).ConfigureAwait(false);
        await tool.App.AssignAsync("aa", "cell-a").ConfigureAwait(false);
        await tool.App.HoldAsync("aa", "cell-b").ConfigureAwait(false);
        await tool.App.ExecuteAsync("""
            insert into framework.failed_jobs (uuid, connection, queue, payload, exception, failed_at) values (gen_random_uuid(), 'database', 'cell-a:default', '{}', 'error', now())
            """).ConfigureAwait(false);
        var login = await tool.LoginAsync("cell-a").ConfigureAwait(false);

        await tool.SucceedAsync("cell:drain", "cell-a").ConfigureAwait(false);
        await tool.SucceedAsync("cell:drain", "cell-a").ConfigureAwait(false);
        Assert.Equal("draining", await tool.StatusAsync("cell-a").ConfigureAwait(false));

        var refusal = await tool.FailAsync("cell:retire", "cell-a").ConfigureAwait(false);
        Assert.Contains("tenants: 1", refusal, StringComparison.Ordinal);
        Assert.Contains("unfinished moves: 1", refusal, StringComparison.Ordinal);
        Assert.Contains("failed jobs: 1", refusal, StringComparison.Ordinal);
        Assert.Contains("a running process: serve on host-1", refusal, StringComparison.Ordinal);
        Assert.Contains("unfinished moves: 1", await tool.FailAsync("cell:retire", "cell-b").ConfigureAwait(false), StringComparison.Ordinal);

        var list = await tool.SucceedAsync("cell:list").ConfigureAwait(false);
        Assert.Contains(login, list, StringComparison.Ordinal);
        Assert.Contains("1 queue, 1 schedule, 1 serve", list, StringComparison.Ordinal);
        Assert.DoesNotContain(tool.Password, list, StringComparison.Ordinal);
        using var json = JsonDocument.Parse(await tool.SucceedAsync("cell:list", "--json").ConfigureAwait(false));
        var first = json.RootElement[0];
        Assert.Equal(2, json.RootElement.GetArrayLength());
        Assert.Equal(
            ("cell-a", "draining", "1.4.0", "http://cell-a:8080", JsonValueKind.Null, login, 1, 1, 0, 1),
            (Text("name"), Text("status"), Text("version"), Text("url"), first.GetProperty("server").ValueKind, Text("login"), Number("tenants"), Number("moves"), Number("jobs"), Number("failed_jobs")));
        Assert.Equal(
            ["queue host-1 1.4.0 True", "schedule host-1 1.4.0 True", "serve host-1 1.4.0 True"],
            first.GetProperty("processes").EnumerateArray().Select(static process => $"{process.GetProperty("role")} {process.GetProperty("host")} {process.GetProperty("version")} {process.GetProperty("answers")}").Order(StringComparer.Ordinal));

        await tool.App.AssignAsync("aa", "cell-b").ConfigureAwait(false);
        await tool.App.ExecuteAsync("delete from framework.failed_jobs").ConfigureAwait(false);
        await tool.StopProcessesAsync().ConfigureAwait(false);
        var session = new NpgsqlConnection(tool.ConnectionOf(login));
        await using var lifetime = session.ConfigureAwait(false);
        await session.OpenAsync(CellApp.Token).ConfigureAwait(false);

        await tool.SucceedAsync("cell:retire", "cell-a").ConfigureAwait(false);

        Assert.Equal("retired", await tool.StatusAsync("cell-a").ConfigureAwait(false));
        Assert.Empty(await tool.App.ExecuteAsync($"select 1 from pg_stat_activity where usename = '{login}'").ConfigureAwait(false));
        var refused = await Assert.ThrowsAsync<PostgresException>(() => CellApp.QueryAsync("select 1", tool.ConnectionOf(login))).ConfigureAwait(false);
        Assert.Equal(PostgresErrorCodes.InvalidAuthorizationSpecification, refused.SqlState);
        await tool.SucceedAsync("cell:retire", "cell-a").ConfigureAwait(false);
        Assert.Contains("is retired", await tool.FailAsync(tool.CreateArguments("cell-a")).ConfigureAwait(false), StringComparison.Ordinal);
        Assert.Contains("now it is retired", await tool.FailAsync("cell:drain", "cell-a").ConfigureAwait(false), StringComparison.Ordinal);
        Assert.Equal("active", await tool.StatusAsync("cell-b").ConfigureAwait(false));

        string? Text(string name) => first.GetProperty(name).GetString();
        int Number(string name) => first.GetProperty(name).GetInt32();
    });

    /// <summary>Two commands at the same moment add two operations. The way back of the second one must not undo the first one.</summary>
    [DatabaseTheory]
    [InlineData("cell.drain", "cell:drain", "draining")]
    [InlineData("cell.retire", "cell:retire", "retired")]
    public Task ACancellationKeepsWhatALaterOperationDid(string action, string command, string status) => CellTool.RunAsync(["cell-a"], async tool =>
    {
        await tool.StartProcessesAsync().ConfigureAwait(false);
        await tool.SucceedAsync(tool.CreateArguments("cell-a")).ConfigureAwait(false);
        await tool.StopProcessesAsync().ConfigureAwait(false);
        var id = Guid.CreateVersion7();
        var cell = await tool.OneAsync("select id from framework.cells").ConfigureAwait(false);
        await tool.SucceedAsync(command, "cell-a").ConfigureAwait(false);
        await tool.Control.AddAsync(id, action, $$"""{"id":"{{cell}}","name":"cell-a","status":"active"}""", "running").ConfigureAwait(false);
        await tool.App.ExecuteAsync($"update framework.operations set started_at = now(), created_at = now() - interval '1 hour' where id = '{id}'").ConfigureAwait(false);

        await tool.SucceedAsync("operation:cancel", id.ToString()).ConfigureAwait(false);

        Assert.Equal(status, await tool.StatusAsync("cell-a").ConfigureAwait(false));
        Assert.Equal(
            status == "draining" ? "True" : "False",
            await tool.OneAsync("select rolcanlogin from pg_roles join framework.cells on rolname = database_login").ConfigureAwait(false));
    });

    [DatabaseFact]
    public Task AMissingCellIsNamed() => CellTool.RunAsync([], async tool =>
    {
        Assert.Equal("[]", (await tool.SucceedAsync("cell:list", "--json").ConfigureAwait(false)).Trim());
        Assert.Contains("There is no cell.", await tool.SucceedAsync("cell:list").ConfigureAwait(false), StringComparison.Ordinal);
        foreach (var command in (string[])["cell:drain", "cell:retire"])
            Assert.Contains("There is no cell 'cell-x'", await tool.FailAsync(command, "cell-x").ConfigureAwait(false), StringComparison.Ordinal);
    });
}
