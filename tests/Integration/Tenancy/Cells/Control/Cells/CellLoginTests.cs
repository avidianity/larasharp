using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Cells;

/// <summary>Creates cells with a control login that is no superuser, and then uses the real logins of the cells.</summary>
public sealed class CellLoginTests
{
    [DatabaseFact]
    public Task ACellReachesOnlyItsOwnTenants() => CellTool.RunAsync(["cell-a", "cell-b"], async tool =>
    {
        var app = tool.App;
        await app.Workspace.CreateTenantsAsync("aa", "bb").ConfigureAwait(false);
        var control = await CellLogin.CreateAsync(app).ConfigureAwait(false);
        await using var controlLifetime = control.ConfigureAwait(false);
        await using var toolLifetime = tool.ConfigureAwait(false);
        await UseControlLoginAsync(app, control).ConfigureAwait(false);

        var refusal = await tool.FailAsync(tool.CreateArguments("cell-a")).ConfigureAwait(false);
        Assert.Contains("may not create logins", refusal, StringComparison.Ordinal);
        Assert.Contains($"revoke all on database {app.Workspace.DatabaseName("aa")} from public", refusal, StringComparison.Ordinal);
        await app.ExecuteAsync($"alter role {control.Name} createrole createdb").ConfigureAwait(false);
        foreach (var code in (string[])["aa", "bb"])
            await app.ExecuteAsync($"alter database \"{app.Workspace.DatabaseName(code)}\" owner to {control.Name}").ConfigureAwait(false);

        await tool.StartProcessesAsync().ConfigureAwait(false);
        await app.ExecuteAsync("alter function start_processes() security definer").ConfigureAwait(false);
        await tool.SucceedAsync(tool.CreateArguments("cell-a")).ConfigureAwait(false);
        await tool.SucceedAsync(tool.CreateArguments("cell-b")).ConfigureAwait(false);
        var a = await tool.LoginAsync("cell-a").ConfigureAwait(false);
        var b = await tool.LoginAsync("cell-b").ConfigureAwait(false);
        foreach (var code in (string[])["aa", "bb"])
        {
            await AssertRefusedAsync("select 1", tool.ConnectionOf(a, app.Workspace.DatabaseName(code))).ConfigureAwait(false);
            await AssertRefusedAsync("select 1", tool.ConnectionOf(b, app.Workspace.DatabaseName(code))).ConfigureAwait(false);
        }

        // 'tenant:create' and a move give these rights together with the tenant.
        var own = app.Workspace.DatabaseName("aa");
        await CellApp.QueryAsync($"grant connect on database \"{own}\" to {a}; grant usage, create on schema public to {a}", app.ServerOf(own)).ConfigureAwait(false);
        await CellApp.QueryAsync("create table notes (id int); insert into notes values (1); alter table notes add column text text", tool.ConnectionOf(a, own)).ConfigureAwait(false);
        Assert.Equal([$"{a} {control.Name}"], await CellApp.QueryAsync("select tableowner, pg_get_userbyid(datdba) from pg_tables, pg_database where tablename = 'notes' and datname = current_database()", tool.ConnectionOf(a, own)).ConfigureAwait(false));
        await AssertRefusedAsync($"alter database \"{own}\" allow_connections true", tool.ConnectionOf(a)).ConfigureAwait(false);
        await AssertRefusedAsync($"grant connect on database \"{app.Workspace.DatabaseName("bb")}\" to {a}", tool.ConnectionOf(a)).ConfigureAwait(false);
        await AssertRefusedAsync("select 1", tool.ConnectionOf(b, own)).ConfigureAwait(false);

        foreach (var change in (string[])
            [
                "update framework.cells set status = 'retired'",
                "update framework.tenants set cell_id = null",
                "update framework.cell_routing set revision = gen_random_uuid()",
                "select * from framework.operations",
                $"set role {b}",
                $"alter role {b} nologin",
            ])
            await AssertRefusedAsync(change, tool.ConnectionOf(a)).ConfigureAwait(false);
        await RunProcessAsync(tool, a).ConfigureAwait(false);

        // The control login ends the sessions and the login without the rights of a superuser.
        await tool.StopProcessesAsync().ConfigureAwait(false);
        await tool.SucceedAsync("cell:retire", "cell-b").ConfigureAwait(false);
        Assert.Equal("False", await tool.OneAsync($"select rolcanlogin from pg_roles where rolname = '{b}'").ConfigureAwait(false));
    });

    /// <summary>The log has every statement of the control login with its values, as an administrator could configure it.</summary>
    [DatabaseFact]
    public Task ThePasswordIsNowhereOnTheServer() => CellTool.RunAsync(["cell-a"], async tool =>
    {
        var app = tool.App;
        var log = await tool.OneAsync("select pg_current_logfile()").ConfigureAwait(false);
        Assert.SkipWhen(log == "null", "The server of the tests needs logging_collector=on, as tools/services.py sets it.");
        var control = await CellLogin.CreateAsync(app).ConfigureAwait(false);
        await using var controlLifetime = control.ConfigureAwait(false);
        await using var toolLifetime = tool.ConfigureAwait(false);
        await UseControlLoginAsync(app, control).ConfigureAwait(false);
        await app.ExecuteAsync($"alter role {control.Name} createrole; alter role {control.Name} set log_statement = 'all'; alter role {control.Name} set log_min_duration_statement = 0").ConfigureAwait(false);
        await tool.StartProcessesAsync().ConfigureAwait(false);
        await app.ExecuteAsync("alter function start_processes() security definer").ConfigureAwait(false);

        await tool.SucceedAsync(tool.CreateArguments("cell-a")).ConfigureAwait(false);

        var login = await tool.LoginAsync("cell-a").ConfigureAwait(false);
        Assert.Equal(["1"], await CellApp.QueryAsync("select 1", tool.ConnectionOf(login)).ConfigureAwait(false));
        var written = string.Join('\n', (await app.ExecuteAsync("""
            select pg_read_file(dir || '/' || name) from current_setting('log_directory') as dir, lateral (select name from pg_ls_logdir()) as files
            """).ConfigureAwait(false)));
        Assert.Contains(login, written, StringComparison.Ordinal);
        Assert.Contains("SCRAM-SHA-256$4096:", written, StringComparison.Ordinal);
        Assert.DoesNotContain(tool.Password, written, StringComparison.Ordinal);
        Assert.Empty(await app.ExecuteAsync($"select 1 from framework.operations as t where t::text like '%{tool.Password}%' or t::text like '%SCRAM%'").ConfigureAwait(false));
        Assert.Empty(await app.ExecuteAsync($"select 1 from framework.cells as t where t::text like '%{tool.Password}%' or t::text like '%SCRAM%'").ConfigureAwait(false));
    });

    /// <summary>Lets the control tool use a login that owns the central tables, but is no superuser.</summary>
    private static async Task UseControlLoginAsync(CellApp app, CellLogin control)
    {
        var central = new NpgsqlConnectionStringBuilder(app.Workspace.Postgres).Database!;
        await control.OwnAsync(central).ConfigureAwait(false);
        app.Set("DB_USERNAME", control.Name);
        app.Set("DB_PASSWORD", control.Password);
    }

    /// <summary>Starts the application itself with the login and the rights that the command gave.</summary>
    private static async Task RunProcessAsync(CellTool tool, string login)
    {
        var app = tool.App;
        await app.AssignAsync("aa", "cell-a").ConfigureAwait(false);
        var settings = await File.ReadAllTextAsync(app.Workspace.PathOf(".env"), CellApp.Token).ConfigureAwait(false);
        app.UseRedisCache();
        foreach (var prefix in (string[])["DB", "TENANCY_DB"])
        {
            app.Set($"{prefix}_USERNAME", login);
            app.Set($"{prefix}_PASSWORD", tool.Password);
        }

        app.Set("APP_INSTANCE", "cell-a");
        await app.Workspace.RunAsync("queue:work", "--stop-when-empty").ConfigureAwait(false);
        await File.WriteAllTextAsync(app.Workspace.PathOf(".env"), settings, CellApp.Token).ConfigureAwait(false);
    }

    private static async Task AssertRefusedAsync(string sql, string server)
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() => CellApp.QueryAsync(sql, server)).ConfigureAwait(false);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
    }
}
