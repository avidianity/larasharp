using Larasharp.Framework.Console;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Servers;
using Larasharp.Framework.Tenancy.Tenants;
using Npgsql;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Cells;

/// <summary>The commands for cells on a central database. It removes the logins that they create, because these belong to the server.</summary>
internal sealed class CellTool : IAsyncDisposable
{
    internal const string Version = "1.4.0";
    internal const string OldCell = "cell-old";
    private readonly IReadOnlyList<IServiceProviderModule> modules;
    private bool isDisposed;

    private CellTool(CellApp app, IServiceProviderModule[] modules)
    {
        App = app;
        this.modules = [new CellsPart(), new TenantsPart(), new ServersPart(), .. modules];
        Control = new ControlApp(app, [.. this.modules]);
        File.WriteAllText(app.Workspace.PathOf("cell.json"), """{"version":"1.4.0","keys":{},"jobs":["send-mail"],"migrations":{"central":[],"tenant":[]}}""");
    }

    internal CellApp App { get; }

    internal ControlApp Control { get; }

    /// <summary>Gets the password of all cells.</summary>
    internal string Password { get; } = $"topsecret-{Guid.NewGuid():N}";

    /// <summary>Gets the server of the tests under its other name, so a cell can have its tenants on a second server.</summary>
    internal string OtherServer { get; private set; } = "";

    internal string CentralDatabase => new NpgsqlConnectionStringBuilder(App.Workspace.Postgres).Database!;

    /// <summary>Runs a test with a tool that can create the given cells.</summary>
    /// <param name="cells">The names of the cells that have a password.</param>
    /// <param name="test">The test.</param>
    /// <param name="modules">More services of the control tool.</param>
    internal static Task RunAsync(string[] cells, Func<CellTool, Task> test, params IServiceProviderModule[] modules) => CellApp.RunAsync(async app =>
    {
        var tool = new CellTool(app, modules);
        await using var lifetime = tool.ConfigureAwait(false);
        foreach (var cell in cells)
            app.Set($"CONTROL_CELL_{cell.ToUpperInvariant().Replace('-', '_')}_PASSWORD", tool.Password);
        tool.UseOtherServer();
        await test(tool).ConfigureAwait(false);
    });

    /// <summary>Runs a test whose control login owns the central tables and may create logins and databases, but is no superuser.</summary>
    /// <param name="cells">The names of the cells that have a password.</param>
    /// <param name="test">The test.</param>
    /// <param name="tenants">The tenants to create, which needs more rights than the control login has. They belong to another cell, as only then a new one is allowed.</param>
    internal static Task RunWithControlLoginAsync(string[] cells, Func<CellTool, CellLogin, Task> test, params string[] tenants) => RunAsync(cells, async tool =>
    {
        await tool.CreateTenantsAsync(tenants).ConfigureAwait(false);
        var control = await CellLogin.CreateAsync(tool.App).ConfigureAwait(false);
        await using var controlLifetime = control.ConfigureAwait(false);

        // PostgreSQL refuses to drop the control login before the logins that it created.
        await using var toolLifetime = tool.ConfigureAwait(false);
        await control.OwnAsync(tool.CentralDatabase).ConfigureAwait(false);
        await tool.App.ExecuteAsync($"alter role {control.Name} createrole createdb").ConfigureAwait(false);
        tool.App.Set("DB_USERNAME", control.Name);
        tool.App.Set("DB_PASSWORD", control.Password);
        tool.App.Set("CONTROL_SERVER_OTHER", $"postgresql://{control.Name}:{control.Password}@{tool.OtherServer}");
        await test(tool, control).ConfigureAwait(false);
    });

    /// <summary>Creates tenants that already belong to cell <c>cell-old</c>.</summary>
    internal async Task CreateTenantsAsync(params string[] codes)
    {
        if (codes.Length == 0)
            return;
        await App.Workspace.CreateTenantsAsync(codes).ConfigureAwait(false);
        await App.AddCellAsync(OldCell).ConfigureAwait(false);
        await App.ExecuteAsync("""update framework.cells set description = '{"version":"1.0.0","keys":{},"jobs":[],"migrations":{"central":[],"tenant":[]}}'""").ConfigureAwait(false);
        foreach (var code in codes)
            await App.AssignAsync(code, OldCell).ConfigureAwait(false);
    }

    /// <summary>Adds only the row of a tenant. The application itself creates none without a cell, once there is one.</summary>
    internal Task AddTenantRowAsync(string code) => App.ExecuteAsync(
        $"insert into framework.tenants (id, code, name, time_zone, status, database_name, created_at, updated_at) values (gen_random_uuid(), '{code}', '{code}', 'UTC', 'active', '{code}', now(), now())");

    /// <summary>Starts the processes of each new cell at once, as a deployment tool would.</summary>
    internal Task StartProcessesAsync() => App.ExecuteAsync($"""
        create function start_processes() returns trigger language plpgsql security definer as $$
        begin
            insert into framework.cell_instances (id, cell_id, role, host, version, state, heartbeat_at)
            select gen_random_uuid(), new.id, role, 'host-1', '{Version}', 'running', now() + interval '1 hour' from unnest(array['serve', 'queue', 'schedule']) as role;
            return null;
        end $$;
        create trigger start_processes after insert on framework.cells for each row execute function start_processes()
        """);

    internal Task StopProcessesAsync() => App.ExecuteAsync("delete from framework.cell_instances");

    internal Task<(int Code, string Output)> CreateAsync(string cell, params string[] options) => Control.RunAsync(CreateArguments(cell, options));

    /// <summary>The connections of the test itself look like those of an unnamed process, so the operator confirms that there is none.</summary>
    internal string[] CreateArguments(string cell, params string[] options) =>
        ["cell:create", cell, $"--url=http://{cell}:8080", $"--description={App.Workspace.PathOf("cell.json")}", "--unnamed-stopped", .. options];

    /// <summary>Runs a command that must succeed.</summary>
    internal async Task<string> SucceedAsync(params string[] args)
    {
        var (code, output) = await Control.RunAsync(args).ConfigureAwait(false);
        Assert.True(code == CommandExitCodes.Success, output);
        return output;
    }

    /// <summary>Runs a command that must fail, and returns its output.</summary>
    internal async Task<string> FailAsync(params string[] args)
    {
        var (code, output) = await Control.RunAsync(args).ConfigureAwait(false);
        Assert.True(code == CommandExitCodes.Failure, output);
        return output;
    }

    /// <summary>Stops a command at a step, as Ctrl+C does. Returns false when it has fewer steps and so came to its end.</summary>
    internal async Task<bool> StopAtAsync(int step, params string[] args)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(CellApp.Token);
        using var output = new StepWriter(stop, step);
        var code = await Framework.Tenancy.CellControl.RunAsync(
            args, App.Workspace.PathOf(""), [new Framework.Tenancy.OperationsPart(), .. modules], output, output, stop.Token).ConfigureAwait(false);
        Assert.Equal(stop.IsCancellationRequested ? CommandExitCodes.Interrupted : CommandExitCodes.Success, code);
        return stop.IsCancellationRequested;
    }

    internal async Task<string> OneAsync(string sql) => Assert.Single(await App.ExecuteAsync(sql).ConfigureAwait(false));

    internal Task<string> StatusAsync(string cell) => OneAsync($"select status from framework.cells where name = '{cell}'");

    internal Task<string> LoginAsync(string cell) => OneAsync($"select database_login from framework.cells where name = '{cell}'");

    internal Task<string> OperationStatusAsync() => OneAsync("select status from framework.operations order by id desc limit 1");

    internal Task<string> OperationAsync() => OneAsync("select id from framework.operations order by id desc limit 1");

    /// <summary>Lists the logins of all cells that this test created, also of removed ones.</summary>
    internal Task<string[]> ListLoginsAsync() => App.ExecuteAsync("""
        select rolname from pg_roles where rolname in (
            select replace(input ->> 'name', '-', '_') || '_' || right(replace(id::text, '-', ''), 16) from framework.operations where action = 'cell.create')
        """);

    /// <summary>Opens a connection with the login of a cell.</summary>
    internal string ConnectionOf(string login, string? database = null) =>
        App.ServerOf(database ?? CentralDatabase, login, Password);

    public async ValueTask DisposeAsync()
    {
        if (isDisposed)
            return;
        isDisposed = true;
        foreach (var login in await ListLoginsAsync().ConfigureAwait(false))
        {
            var used = await App.ExecuteAsync(
                $"""
                select datname from pg_database
                where datname <> current_database() and oid in (select dbid from pg_shdepend where refclassid = 'pg_authid'::regclass and refobjid = '{login}'::regrole)
                    or datname <> current_database() and oid in (
                        select objid from pg_shdepend where classid = 'pg_database'::regclass and refclassid = 'pg_authid'::regclass and refobjid = '{login}'::regrole)
                """).ConfigureAwait(false);
            foreach (var database in used)
                await (database == "postgres"
                    ? CellApp.QueryAsync($"drop owned by {login}", App.ServerOf(database))
                    : App.ExecuteAsync($"drop database \"{database}\" with (force)")).ConfigureAwait(false);
            await App.ExecuteAsync($"drop owned by {login}; drop role {login}").ConfigureAwait(false);
        }
    }

    private void UseOtherServer()
    {
        var server = new NpgsqlConnectionStringBuilder(App.Workspace.Postgres);
        OtherServer = $"{(server.Host == "localhost" ? "127.0.0.1" : "localhost")}:{server.Port.ToString(CultureInfo.InvariantCulture)}";
        App.Set("CONTROL_SERVER_OTHER", $"postgresql://{Uri.EscapeDataString(server.Username!)}:{Uri.EscapeDataString(server.Password!)}@{OtherServer}");
    }
}
