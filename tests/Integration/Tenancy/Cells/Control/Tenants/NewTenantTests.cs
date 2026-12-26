using Larasharp.Framework.Console;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Tenants;

/// <summary>The control tool prepares a tenant, and the cell finishes it with the rights of its own login.</summary>
[Trait("Category", "Integration")]
public sealed class NewTenantTests
{
    private const string Tenants = "select code, name, time_zone, status, cell_id is not null from framework.tenants order by code";

    [DatabaseFact]
    public Task TheCellFinishesATenantWithItsOwnRights() => ControlledCell.RunAsync(async cell =>
    {
        var before = await cell.App.ExecuteAsync("select revision from framework.cell_routing").ConfigureAwait(false);

        var (code, output) = await cell.CreateAsync("acme", "--name=Acme Inc", "--time-zone=Europe/Vienna", "--hostname=WWW.acme.example", "--hostname=acme.example").ConfigureAwait(false);

        Assert.True(code == CommandExitCodes.Success, output);
        Assert.Contains("  tenant:create acme --hostname=www.acme.example --hostname=acme.example", output, StringComparison.Ordinal);
        Assert.Equal(["acme Acme Inc Europe/Vienna provisioning True"], await cell.App.ExecuteAsync(Tenants).ConfigureAwait(false));
        Assert.NotEqual(before, await cell.App.ExecuteAsync("select revision from framework.cell_routing").ConfigureAwait(false));
        var database = await cell.DatabaseOfAsync("acme").ConfigureAwait(false);
        Assert.Equal(
            [$"{cell.Operator.Name} True False True True"],
            await cell.App.ExecuteAsync($"""
                select pg_get_userbyid(datdba), datallowconn,
                    exists (select from aclexplode(datacl) where grantee = 0),
                    has_database_privilege('{cell.Login.Name}', oid, 'CONNECT'), has_database_privilege('{cell.Login.Name}', oid, 'CREATE')
                from pg_database where datname = '{database}'
                """).ConfigureAwait(false));

        await cell.App.Workspace.RunAsync("tenant:create", "acme", "--hostname=www.acme.example", "--hostname=acme.example").ConfigureAwait(false);

        Assert.Equal(["acme Acme Inc Europe/Vienna active True"], await cell.App.ExecuteAsync(Tenants).ConfigureAwait(false));
        Assert.Equal(
            ["www.acme.example", "acme.example"],
            await cell.App.ExecuteAsync("select hostname from framework.tenant_hostnames order by created_at").ConfigureAwait(false));
        Assert.Equal(
            [cell.Login.Name],
            await CellApp.QueryAsync("select distinct pg_get_userbyid(relowner) from pg_class where relkind = 'r' and relnamespace::regnamespace::text !~ '^(pg_|information_schema)'", cell.App.ServerOf(database)).ConfigureAwait(false));
        var (checkCode, problems) = await cell.Control.RunAsync("server:check").ConfigureAwait(false);
        Assert.True(checkCode == CommandExitCodes.Success, problems);

        // A second run starts a new operation, which only finds the finished tenant.
        (code, var again) = await cell.CreateAsync("acme", "--name=Acme Inc", "--time-zone=Europe/Vienna", "--hostname=www.acme.example", "--hostname=acme.example").ConfigureAwait(false);
        Assert.Equal(CommandExitCodes.Success, code);
        Assert.Contains("Tenant 'acme' is already active.", again, StringComparison.Ordinal);
        Assert.Equal(["done", "done"], await cell.App.ExecuteAsync("select status from framework.operations order by status").ConfigureAwait(false));
        var stored = string.Join('\n', await cell.App.ExecuteAsync("select operations::text from framework.operations").ConfigureAwait(false));
        foreach (var secret in new[] { cell.Operator.Password, cell.Login.Password })
            Assert.DoesNotContain(secret, output + again + problems + stored, StringComparison.Ordinal);
    });

    [DatabaseTheory]
    [InlineData("Acme", "", "A tenant code has")]
    [InlineData("acme", "--time-zone=Mars/Base", "is not a known time zone")]
    [InlineData("acme", "--name= ", "must not be empty")]
    [InlineData("acme", "--hostname=not_a_host/x", "is not a valid hostname")]
    [InlineData("acme", "--hostname=a.example:8080", "'a.example:8080' has a port")]
    [InlineData("acme", "--hostname=API.example", "'api.example' is in TENANCY_SHARED_HOSTS")]
    [InlineData("acme", "--hostname=taken.example", "already belongs to tenant 'first'")]
    [InlineData("first", "", "already exists in cell 'cell-a', and is not finished. Run this command in cell 'cell-a': tenant:create first --hostname=taken.example")]
    [InlineData("acme", "sql:update framework.cells set status = 'draining'", "is draining")]
    [InlineData("acme", "sql:update framework.cells set database_login = 'nobody'", "'nobody' of cell 'cell-a' does not exist")]
    [InlineData("acme", "sql:update framework.cells set database_login = '{control}'", "of the control tool")]
    [InlineData("acme", "sql:alter role {cell} superuser", "has one of the attributes superuser")]
    [InlineData("acme", "sql:alter role {cell} createdb", "has one of the attributes superuser, createdb")]
    [InlineData("acme", "sql:alter role {cell} createrole", "has one of the attributes superuser")]
    [InlineData("acme", "sql:alter role {cell} replication", "has one of the attributes superuser")]
    [InlineData("acme", "sql:grant pg_execute_server_program to {cell}", "or in pg_execute_server_program")]
    [InlineData("acme", "sql:grant pg_write_server_files to {cell}", "or pg_write_server_files")]
    [InlineData("acme", "sql:revoke {cell} from {control}", "may not act for the login")]
    [InlineData("acme", "sql:alter role {control} nocreatedb", "may not create databases")]
    public Task ARefusalChangesNothing(string code, string change, string expected) => ControlledCell.RunAsync(async cell =>
    {
        Assert.Equal(CommandExitCodes.Success, (await cell.CreateAsync("first", "--hostname=taken.example").ConfigureAwait(false)).Code);
        cell.App.Set("TENANCY_SHARED_HOSTS", "api.example");
        string[] options = change.StartsWith("--", StringComparison.Ordinal) ? [change] : [];
        if (change.StartsWith("sql:", StringComparison.Ordinal))
        {
            await cell.App.ExecuteAsync(change[4..]
                .Replace("{control}", cell.Operator.Name, StringComparison.Ordinal)
                .Replace("{cell}", cell.Login.Name, StringComparison.Ordinal)).ConfigureAwait(false);
        }

        var (exitCode, output) = await cell.CreateAsync(code, options).ConfigureAwait(false);

        Assert.Equal(CommandExitCodes.Failure, exitCode);
        Assert.Contains(expected, output, StringComparison.Ordinal);
        Assert.Equal(["first first UTC provisioning True"], await cell.App.ExecuteAsync(Tenants).ConfigureAwait(false));
        Assert.Empty(await cell.DatabasesAsync("acme").ConfigureAwait(false));
        Assert.Equal(["done", "failed"], await cell.App.ExecuteAsync("select status from framework.operations order by status").ConfigureAwait(false));
    });

    [DatabaseFact]
    public Task TheCellMustHaveAName() => ControlledCell.RunAsync(async cell =>
    {
        Assert.Equal(CommandExitCodes.Invalid, (await cell.Control.RunAsync("tenant:create", "acme").ConfigureAwait(false)).Code);
        Assert.Equal(CommandExitCodes.Failure, (await cell.Control.RunAsync("tenant:create", "acme", "--cell=other").ConfigureAwait(false)).Code);
    });

    /// <summary>A pause ends again, so the tenant is as finished as an active one.</summary>
    [DatabaseFact]
    public Task ASecondRunFindsAPausedTenant() => ControlledCell.RunAsync(async cell =>
    {
        await cell.CreateCompleteAsync("acme").ConfigureAwait(false);
        await cell.App.ExecuteAsync("update framework.tenants set status = 'paused'").ConfigureAwait(false);

        var (code, output) = await cell.CreateAsync("acme").ConfigureAwait(false);

        Assert.True(code == CommandExitCodes.Success, output);
        Assert.Contains("Tenant 'acme' is already paused.", output, StringComparison.Ordinal);
    });

    [DatabaseFact]
    public Task ASecondRunBeforeTheCellFinishedShowsTheNextCommandAgain() => ControlledCell.RunAsync(async cell =>
    {
        Assert.Equal(CommandExitCodes.Success, (await cell.CreateAsync("acme").ConfigureAwait(false)).Code);

        var (code, output) = await cell.CreateAsync("acme").ConfigureAwait(false);

        Assert.True(code == CommandExitCodes.Success, output);
        Assert.Contains("Run this command in cell 'cell-a' to finish it:", output, StringComparison.Ordinal);
        Assert.Equal(["done", "done"], await cell.App.ExecuteAsync("select status from framework.operations").ConfigureAwait(false));
        Assert.Equal([await cell.DatabaseOfAsync("acme").ConfigureAwait(false)], await cell.DatabasesAsync("acme").ConfigureAwait(false));
    });

    /// <summary>The first line of the pair joins the same operation or finds its tenant, and the second one asks for something else.</summary>
    [DatabaseTheory]
    [InlineData("acme", 2)]
    [InlineData("Other name", 1)]
    public Task TwoProcessesCreateOneTenant(string name, int successes) => ControlledCell.RunAsync(async cell =>
    {
        var results = await Task.WhenAll(cell.CreateAsync("acme", "--name=acme"), cell.CreateAsync("acme", $"--name={name}")).ConfigureAwait(false);

        Assert.True(successes == results.Count(static result => result.Code == CommandExitCodes.Success), string.Join("\n", results));
        Assert.Single(await cell.App.ExecuteAsync(Tenants).ConfigureAwait(false));
        Assert.Equal([await cell.DatabaseOfAsync("acme").ConfigureAwait(false)], await cell.DatabasesAsync("acme").ConfigureAwait(false));
        await cell.App.Workspace.RunAsync("tenant:create", "acme").ConfigureAwait(false);
    });

    /// <summary>A cell that drains takes no new tenant, but a tenant that it already has can be finished.</summary>
    [DatabaseTheory]
    [InlineData("assign", false)]
    [InlineData("create", true)]
    public Task TheCellDrainsMeanwhile(string step, bool succeeds) => ControlledCell.RunAsync(async cell =>
    {
        Task<(int Code, string Output)> running;
        await using ((await cell.HoldAsync(step).ConfigureAwait(false)).ConfigureAwait(false))
        {
            running = cell.CreateAsync("acme");
            await CellApp.WaitAsync(cell.IsHeldAsync).ConfigureAwait(false);
            await cell.App.ExecuteAsync("update framework.cells set status = 'draining'").ConfigureAwait(false);
        }

        var (code, output) = await running.ConfigureAwait(false);

        Assert.True(code == (succeeds ? CommandExitCodes.Success : CommandExitCodes.Failure), output);
        Assert.Equal(succeeds ? 1 : 0, (await cell.App.ExecuteAsync(Tenants).ConfigureAwait(false)).Length);
        Assert.Equal(succeeds ? 1 : 0, (await cell.DatabasesAsync("acme").ConfigureAwait(false)).Length);
        Assert.Equal([succeeds ? "done" : "failed"], await cell.App.ExecuteAsync("select status from framework.operations").ConfigureAwait(false));
        if (!succeeds)
            Assert.Contains("is draining", output, StringComparison.Ordinal);
    });

    /// <summary>Somebody can take a name between the check and the insertion.</summary>
    [DatabaseFact]
    public Task AnotherProgramTakesTheHostnameMeanwhile() => ControlledCell.RunAsync(async cell =>
    {
        Task<(int Code, string Output)> running;
        await using ((await cell.HoldAsync("assign").ConfigureAwait(false)).ConfigureAwait(false))
        {
            running = cell.CreateAsync("acme", "--hostname=acme.example");
            await CellApp.WaitAsync(cell.IsHeldAsync).ConfigureAwait(false);
            await cell.App.ExecuteAsync("""
                insert into framework.tenants (id, code, name, time_zone, status, database_name, created_at, updated_at) values (gen_random_uuid(), 'other', 'other', 'UTC', 'active', 'other', now(), now());
                insert into framework.tenant_hostnames (hostname, tenant_id, created_at) select 'acme.example', id, now() from framework.tenants
                """).ConfigureAwait(false);
        }

        var (code, output) = await running.ConfigureAwait(false);

        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains("The hostname 'acme.example' already belongs to tenant 'other'.", output, StringComparison.Ordinal);
        Assert.Equal(["failed"], await cell.App.ExecuteAsync("select status from framework.operations").ConfigureAwait(false));
        Assert.Equal(["other"], await cell.App.ExecuteAsync("select code from framework.tenants").ConfigureAwait(false));
    });
}
