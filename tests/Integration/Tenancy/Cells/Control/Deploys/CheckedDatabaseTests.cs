using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Deploys;

/// <summary>Which databases <c>cell:check</c> reads, with which login, and what it prints about them.</summary>
[Trait("Category", "Integration")]
public sealed class CheckedDatabaseTests
{
    private const string Pending = "20991231000000_pending";
    private const string Foreign = "insert into public.migrations (name, checksum, batch) values ('20200101000000_other', 'x', 9)";

    /// <summary>A database of another cell can be ahead, and so shows that a process already uses a table.</summary>
    [DatabaseFact]
    public Task TheTenantsOfOtherCellsCount() => DeployTool.RunAsync(async tool =>
    {
        var database = await CreateAsync(tool, "beta").ConfigureAwait(false);
        await tool.Cell.CreateCompleteAsync("acme").ConfigureAwait(false);
        await tool.App.ExecuteAsync("""
            insert into framework.cells (id, name, version_line, version, api_url, database_server, database_login, description, status)
            select gen_random_uuid(), 'cell-b', version_line, version, 'http://cell-b', database_server, database_login, description, status from framework.cells;
            update framework.tenants set cell_id = (select id from framework.cells where name = 'cell-b') where code = 'beta'
            """).ConfigureAwait(false);
        await AddSafeMigrationAsync(tool).ConfigureAwait(false);
        await tool.CheckAsync(0).ConfigureAwait(false);
        await CellApp.QueryAsync(Foreign, database).ConfigureAwait(false);

        var output = await tool.CheckAsync(1).ConfigureAwait(false);

        Assert.Contains("not complete for tenant 'acme': The database 'beta' has the migration '20200101000000_other'", output, StringComparison.Ordinal);
    });

    /// <summary>The migration runner uses the login of the cell, also when another login owns the table of the migrations.</summary>
    [DatabaseFact]
    public Task TheLoginOfTheCellDecidesTheSearchPath() => DeployTool.RunAsync(async tool =>
    {
        var database = await CreateAsync(tool, "acme").ConfigureAwait(false);
        await CellApp.QueryAsync($"alter table public.migrations owner to {tool.Cell.Operator.Name}", database).ConfigureAwait(false);
        await tool.CheckAsync(0).ConfigureAwait(false);
        await tool.App.ExecuteAsync($"alter role {tool.Cell.Login.Name} in database \"{await tool.Cell.DatabaseOfAsync("acme").ConfigureAwait(false)}\" set search_path = other").ConfigureAwait(false);

        var output = await tool.CheckAsync(1).ConfigureAwait(false);

        Assert.Contains($"The login '{tool.Cell.Login.Name}' or the database", output, StringComparison.Ordinal);
    });

    /// <summary>Only an empty database of an unfinished tenant needs no check. One with migrations is like any other.</summary>
    [DatabaseFact]
    public Task AnUnfinishedTenantIsCheckedAsSoonAsItHasMigrations() => DeployTool.RunAsync(async tool =>
    {
        await tool.AddMigrationAsync("tenant", Pending, "alter table items drop column name;").ConfigureAwait(false);
        await tool.DescribeAsync(DeployTool.NewVersion).ConfigureAwait(false);
        File.Delete(tool.App.Workspace.PathOf("database", "tenant", "migrations", "pgsql", $"{Pending}.sql"));
        Assert.Equal(0, (await tool.Cell.CreateAsync("acme").ConfigureAwait(false)).Code);
        await tool.CheckAsync(0).ConfigureAwait(false);

        await tool.App.ExecuteAsync("update framework.tenants set status = 'active'").ConfigureAwait(false);
        Assert.Contains("must not run in tenant 'acme'", await tool.CheckAsync(1).ConfigureAwait(false), StringComparison.Ordinal);
        await tool.App.ExecuteAsync("update framework.tenants set status = 'provisioning'").ConfigureAwait(false);

        await tool.App.Workspace.RunAsync("tenant:create", "acme").ConfigureAwait(false);
        await tool.App.ExecuteAsync("update framework.tenants set status = 'provisioning'").ConfigureAwait(false);

        Assert.Contains("must not run in tenant 'acme'", await tool.CheckAsync(1).ConfigureAwait(false), StringComparison.Ordinal);
    });

    /// <summary>A cell chooses the names in its databases, and an escape character could change what the operator sees.</summary>
    [DatabaseFact]
    public Task TheOutputHasNoControlCharacters() => DeployTool.RunAsync(async tool =>
    {
        var database = await CreateAsync(tool, "acme").ConfigureAwait(false);
        await CellApp.QueryAsync(Foreign.Replace("'20200101000000_other'", "e'\\x1b[2Jother'", StringComparison.Ordinal), database).ConfigureAwait(false);

        var output = await tool.CheckAsync(1).ConfigureAwait(false);

        Assert.Contains("Migration '[2Jother' must not run in tenant 'acme'", output, StringComparison.Ordinal);
        Assert.DoesNotContain('\e', output);
    });

    /// <summary>A cell that already ran can use keys and jobs that nobody wrote down.</summary>
    [DatabaseTheory]
    [InlineData("null", "Cell 'cell-a' has no stored description, so the check does not know the keys, jobs and migrations of the running version.")]
    [InlineData("description - 'keys' - 'jobs'", "The stored description of cell 'cell-a' has no keys and jobs, so the check does not know those of the running version.")]
    [InlineData("description - 'jobs'", "The stored description of cell 'cell-a' has no jobs, so")]
    public Task WhatTheCheckDoesNotKnowIsAProblem(string description, string expected) => DeployTool.RunAsync(async tool =>
    {
        await tool.CheckAsync(0).ConfigureAwait(false);
        await tool.App.ExecuteAsync($"update framework.cells set description = {description}").ConfigureAwait(false);

        var output = await tool.CheckAsync(1).ConfigureAwait(false);

        Assert.Contains(expected, output, StringComparison.Ordinal);
        Assert.Contains("Start version 1.0.0 at another address, and switch to it with 'cell:switch' and the output of its 'cell:describe'.", output, StringComparison.Ordinal);
    });

    /// <summary>At the end of a rotation the old key goes away, and only the operator knows whether something still uses it.</summary>
    [DatabaseFact]
    public Task AKeyThatGoesAwayIsAWarning() => DeployTool.RunAsync(async tool =>
    {
        var json = await tool.DescribeAsync(DeployTool.OldVersion, static json => json["keys"]!["APP_KEY"]!.AsArray().Add((JsonNode)"older")).ConfigureAwait(false);
        await tool.StoreAsync(json).ConfigureAwait(false);
        await tool.DescribeAsync(DeployTool.NewVersion).ConfigureAwait(false);

        var output = await tool.CheckAsync(0).ConfigureAwait(false);

        Assert.Contains("Version 1.0.1 does not know 1 of the previous keys that the running version accepts for APP_KEY.", output, StringComparison.Ordinal);
        Assert.Contains("The check found no problem, but read the warnings.", output, StringComparison.Ordinal);
    });

    /// <summary>The check looks at the other databases only when a migration waits.</summary>
    private static async Task AddSafeMigrationAsync(DeployTool tool)
    {
        await tool.AddMigrationAsync("tenant", Pending, "create table notes (id bigint primary key);").ConfigureAwait(false);
        await tool.DescribeAsync(DeployTool.NewVersion).ConfigureAwait(false);
    }

    private static async Task<string> CreateAsync(DeployTool tool, string code)
    {
        await tool.Cell.CreateCompleteAsync(code).ConfigureAwait(false);
        return tool.App.ServerOf(await tool.Cell.DatabaseOfAsync(code).ConfigureAwait(false));
    }
}
