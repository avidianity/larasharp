using Larasharp.Framework.Console;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Servers;

[Trait("Category", "Integration")]
public sealed class ServerCheckTests
{
    private const string Insert = "insert into framework.tenants (id, code, name, time_zone, status, database_name, cell_id, created_at, updated_at)";

    [DatabaseTheory]
    [InlineData(true)]
    [InlineData(false)]
    public Task AServerThatDoesNotAnswerDoesNotStopTheCheck(bool isSilent) => ControlledCell.RunAsync(async cell =>
    {
        // Nobody answers on the backlog of this listener, as behind a firewall that drops everything.
        using var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start();
        await cell.CreateCompleteAsync("acme").ConfigureAwait(false);
        await cell.App.ExecuteAsync($"{Insert} select gen_random_uuid(), 'other', 'other', 'UTC', 'active', 'missing_database', id, now(), now() from framework.cells").ConfigureAwait(false);
        await cell.App.AddCellAsync("cell-b").ConfigureAwait(false);
        var port = ((IPEndPoint)silent.LocalEndpoint).Port;
        if (!isSilent)
            silent.Stop();
        await cell.App.ExecuteAsync($$$"""
            update framework.cells set database_server = '127.0.0.1:{{{port}}}', description = '{"version":"1.0.0","keys":{"APP_KEY":["one"]}}' where name = 'cell-b'
            """).ConfigureAwait(false);
        cell.App.Set("CONTROL_SERVER_SILENT", $"postgresql://control:{cell.Operator.Password}@127.0.0.1:{port}");
        var startedAt = Stopwatch.GetTimestamp();

        var output = await FailAsync(cell, problems: 2).ConfigureAwait(false);

        Assert.True(Stopwatch.GetElapsedTime(startedAt) < TimeSpan.FromSeconds(25));
        Assert.Contains($"The check of server '127.0.0.1:{port}' is not complete. A PostgreSQL server does not answer.", output, StringComparison.Ordinal);
        Assert.Contains("Tenant 'other' has no database.", output, StringComparison.Ordinal);
        Assert.DoesNotContain(cell.Operator.Password, output, StringComparison.Ordinal);
    });

    /// <summary>Each change breaks one thing. The first part of a change names the database where it runs.</summary>
    [DatabaseTheory]
    [InlineData("central", "update framework.tenants set cell_id = null", "Tenant 'acme' has no cell.")]
    [InlineData("central", "update framework.cells set status = 'retired'", "belongs to cell 'cell-a', which is retired.")]
    [InlineData("central", "update framework.tenants set status = 'provisioning'", "Tenant 'acme' is not finished.")]
    [InlineData("central", "update framework.tenants set database_name = 'missing_database'", "Tenant 'acme' has no database.")]
    [InlineData("central", "update framework.cells set description = null", "has no stored description")]
    [InlineData("central", "update framework.cells set description = '[]'", "cannot read the stored description of cell 'cell-a'")]
    [InlineData("central", "update framework.cells set database_server = 'nowhere.internal:5432'", "has no login for the PostgreSQL server 'nowhere.internal:5432'")]
    [InlineData("central", "insert into framework.jobs (queue, payload, attempts, available_at, created_at) select 'cell-b:default', jsonb_build_object('isolation', id), 0, now(), now() from framework.tenants", "has 1 queued jobs of tenant 'acme', but the cell of this tenant does not read this queue. Give it these jobs with 'tenant:take-jobs acme'.")]
    [InlineData("central", "insert into framework.jobs (queue, payload, attempts, available_at, created_at) values ('default', '{}', 0, now(), now())", "Queue 'default' has 1 queued jobs without a tenant")]
    [InlineData("central", "insert into framework.jobs (queue, payload, attempts, available_at, created_at) values ('cell-a:default', '{\"isolation\":\"gone\"}', 0, now(), now())", "jobs of a tenant that does not exist")]
    [InlineData("central", "insert into framework.failed_jobs (uuid, connection, queue, payload, exception, failed_at) select gen_random_uuid(), 'database', 'default', jsonb_build_object('isolation', id), '', now() from framework.tenants", "has 1 failed jobs of tenant 'acme'")]
    [InlineData("central", "alter role {cell} nologin", "may not log in")]
    [InlineData("central", "alter role {cell} superuser", "has one of the attributes superuser")]
    [InlineData("central", "update pg_database set datconnlimit = -2 where datname = '{database}'", "Somebody began to drop database '{database}'")]
    [InlineData("central", "revoke create on database {database} from {cell}", "has no right to create schemas in")]
    [InlineData("central", "insert into framework.tenant_hostnames (hostname, tenant_id, created_at) select 'api.example', id, now() from framework.tenants", "has the hostname 'api.example', but TENANCY_SHARED_HOSTS")]
    [InlineData("central", "insert into framework.tenant_hostnames (hostname, tenant_id, created_at) select 'acme.example', id, now() from framework.tenants; update framework.tenants set status = 'provisioning'", "in cell 'cell-a': tenant:create acme --hostname=acme.example")]
    [InlineData("central", "alter database {database} owner to {cell}", "belongs to the login '{cell}'")]
    [InlineData("central", "alter database {database} allow_connections false", "is closed, but no move is running")]
    [InlineData("central", "grant connect on database {database} to public", "Every login of the server has rights")]
    [InlineData("central", "revoke connect on database {database} from {cell}", "has no right to connect")]
    [InlineData("tenant", "revoke create on schema public from {cell}", "needs the rights usage and create")]
    [InlineData("tenant", "create table foreign_table (id serial)", "has an object of another login. Run there: alter table public.foreign_table owner to {cell}")]
    [InlineData("tenant", "update framework.tenant_owner set tenant_id = gen_random_uuid()", "does not have the mark of tenant 'acme'")]
    [InlineData("tenant", "create function \"a\u001b[2J\nb\"() returns integer language sql as 'select 1'", "Run there: alter routine public.\"a[2Jb\"() owner to {cell}")]
    [InlineData("tenant", "drop table framework.tenant_owner", "does not have the mark of tenant 'acme'")]
    public Task ItReportsWhatIsWrong(string place, string change, string expected) => ControlledCell.RunAsync(async cell =>
    {
        cell.App.Set("TENANCY_SHARED_HOSTS", "api.example");
        await cell.CreateCompleteAsync("acme").ConfigureAwait(false);
        var (code, output) = await cell.Control.RunAsync("server:check").ConfigureAwait(false);
        Assert.True(code == CommandExitCodes.Success, output);
        var database = await cell.DatabaseOfAsync("acme").ConfigureAwait(false);
        await CellApp.QueryAsync(Fill(change), place == "central" ? cell.App.Workspace.Postgres! : cell.App.ServerOf(database)).ConfigureAwait(false);

        (code, output) = await cell.Control.RunAsync("server:check").ConfigureAwait(false);

        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains(Fill(expected), output, StringComparison.Ordinal);
        Assert.Contains("The check found 1 problems.", output, StringComparison.Ordinal);
        Assert.DoesNotContain(cell.Operator.Password, output, StringComparison.Ordinal);
        Assert.DoesNotContain(cell.Login.Password, output, StringComparison.Ordinal);

        string Fill(string text) => text
            .Replace("{cell}", cell.Login.Name, StringComparison.Ordinal)
            .Replace("{database}", database, StringComparison.Ordinal);
    });

    /// <summary>The login of another cell could read the data of the tenant.</summary>
    [DatabaseFact]
    public Task ItReportsTheLoginOfAnotherCell() => ControlledCell.RunAsync(async cell =>
    {
        await cell.CreateCompleteAsync("acme").ConfigureAwait(false);
        var other = await CellLogin.CreateAsync(cell.App).ConfigureAwait(false);
        await using var lifetime = other.ConfigureAwait(false);
        await cell.App.AddCellAsync("cell-b", "retired").ConfigureAwait(false);
        await cell.App.ExecuteAsync($"update framework.cells set database_login = '{other.Name}' where name = 'cell-b'").ConfigureAwait(false);
        await cell.App.ExecuteAsync($"grant connect on database {await cell.DatabaseOfAsync("acme").ConfigureAwait(false)} to {other.Name}").ConfigureAwait(false);

        Assert.Contains($"The login '{other.Name}' of another cell has rights", await FailAsync(cell).ConfigureAwait(false), StringComparison.Ordinal);
        // The database would go away with the login, so the right goes first.
        await cell.App.ExecuteAsync($"revoke connect on database {await cell.DatabaseOfAsync("acme").ConfigureAwait(false)} from {other.Name}").ConfigureAwait(false);
    });

    [DatabaseFact]
    public Task ItReportsAnOldCopyButNotTheDatabaseInUse() => ControlledCell.RunAsync(async cell =>
    {
        await cell.CreateCompleteAsync("acme").ConfigureAwait(false);
        await cell.CreateCompleteAsync("copy").ConfigureAwait(false);
        await cell.App.AddCellAsync("cell-b", "retired").ConfigureAwait(false);
        var used = await cell.DatabaseOfAsync("acme").ConfigureAwait(false);
        var old = await cell.DatabaseOfAsync("copy").ConfigureAwait(false);
        await cell.App.HoldAsync("acme", "cell-b", "copying", old).ConfigureAwait(false);
        await cell.App.ExecuteAsync("delete from framework.tenants where code = 'copy'").ConfigureAwait(false);
        await cell.App.ExecuteAsync($"update framework.tenant_moves set source_server = '{cell.Server}', target_server = '{cell.Server}'").ConfigureAwait(false);

        // The move holds the tenant, so its databases can be in any state.
        await cell.App.ExecuteAsync($"alter database {used} allow_connections false").ConfigureAwait(false);
        var (code, output) = await cell.Control.RunAsync("server:check").ConfigureAwait(false);
        Assert.True(code == CommandExitCodes.Success, output);
        await cell.App.ExecuteAsync($"alter database {used} allow_connections true").ConfigureAwait(false);

        await cell.App.ExecuteAsync("update framework.tenants set move_id = null; update framework.tenant_moves set state = 'reverted'").ConfigureAwait(false);
        output = await FailAsync(cell).ConfigureAwait(false);
        Assert.Contains($"still has the old copy '{old}' of tenant 'acme'", output, StringComparison.Ordinal);

        // The tenant came back to its first database, which a finished move names as its source.
        await cell.App.ExecuteAsync("update framework.tenant_moves set state = 'done', switched_at = now()").ConfigureAwait(false);
        (code, output) = await cell.Control.RunAsync("server:check").ConfigureAwait(false);
        Assert.True(code == CommandExitCodes.Success, output);

        // Also in a retired cell, this is the only database of the tenant.
        await cell.App.ExecuteAsync($"update framework.cells set database_server = '{cell.Server}'; update framework.tenants set cell_id = (select id from framework.cells where name = 'cell-b')").ConfigureAwait(false);
        Assert.Contains("which is retired", await FailAsync(cell).ConfigureAwait(false), StringComparison.Ordinal);
    });

    /// <summary>The operator must learn that a move or a creation can have caused a report.</summary>
    [DatabaseFact]
    public Task ItSaysWhenAnotherCommandWorkedMeanwhile() => ControlledCell.RunAsync(async cell =>
    {
        await cell.CreateCompleteAsync("acme").ConfigureAwait(false);
        await cell.App.ExecuteAsync("update framework.cells set description = null").ConfigureAwait(false);
        cell.Proxy.DelayNext(TimeSpan.FromSeconds(2));
        var running = cell.Control.RunAsync("server:check");
        while (!running.IsCompleted)
        {
            await cell.App.ExecuteAsync("update framework.cell_routing set revision = gen_random_uuid()").ConfigureAwait(false);
            await Task.Delay(50, CellApp.Token).ConfigureAwait(false);
        }

        var (code, output) = await running.ConfigureAwait(false);

        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains("run the check again", output, StringComparison.Ordinal);
    });

    private static async Task<string> FailAsync(ControlledCell cell, int problems = 1)
    {
        var (code, output) = await cell.Control.RunAsync("server:check").ConfigureAwait(false);
        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains($"The check found {problems} problems.", output, StringComparison.Ordinal);
        return output;
    }
}
