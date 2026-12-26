using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Tenancy.Databases;
using Larasharp.Framework.Tenancy.Moves;
using Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;
using Larasharp.Tests.Integration.Tenancy.Jobs;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Moves;

/// <summary>
/// Tenant <c>acme</c> in cell <c>cell-a</c>, and cell <c>cell-b</c> with another login and a newer version, on the same or on a second PostgreSQL server.
/// The processes are rows of the computer <c>host-1</c> that always answer and follow each change of the routing.
/// </summary>
internal sealed class TwoCells
{
    private readonly string administratorB;
    private readonly string loginB;
    private readonly string passwordB;
    private readonly string serverB;

    private TwoCells(ControlledCell cell, string administratorB, string loginB, string passwordB)
    {
        Cell = cell;
        (this.administratorB, this.loginB, this.passwordB) = (administratorB, loginB, passwordB);
        var address = new NpgsqlConnectionStringBuilder(administratorB);
        serverB = $"{address.Host}:{address.Port}";
    }

    internal ControlledCell Cell { get; }

    internal CellApp App => Cell.App;

    internal string LoginB => loginB;

    internal string ServerB => serverB;

    /// <summary>Runs a test with both cells. Without a second server, <c>cell-b</c> knows the only one by another address.</summary>
    internal static Task RunAsync(Func<TwoCells, Task> test, SecondServer? second = null, params IServiceProviderModule[] parts) => ControlledCell.RunAsync(async cell =>
    {
        var app = cell.App;
        var login = await CellLogin.CreateAsync(app).ConfigureAwait(false);
        await using var lifetime = login.ConfigureAwait(false);
        var administrator = app.Workspace.Postgres!;
        await app.ExecuteAsync($"grant {cell.Login.Name} to {cell.Operator.Name} with admin true, inherit true, set true").ConfigureAwait(false);
        if (second is null)
        {
            await app.ExecuteAsync($"grant {login.Name} to {cell.Operator.Name} with admin true, inherit true, set true").ConfigureAwait(false);
        }
        else
        {
            administrator = await second.GetAddressAsync().ConfigureAwait(false);
            await CellApp.QueryAsync($"""
                create role {cell.Operator.Name} login password '{cell.Operator.Password}' createdb createrole;
                create role {login.Name} login password '{login.Password}';
                grant {login.Name} to {cell.Operator.Name} with admin true, inherit true, set true
                """, administrator).ConfigureAwait(false);
            app.Set("CONTROL_POSTGRES_TOOLS", second.Tools);
            app.Set("CONTROL_DUMP_FOLDER", second.Folder);
        }

        var cells = new TwoCells(cell, administrator, login.Name, login.Password);
        await cells.StartAsync().ConfigureAwait(false);
        await test(cells).ConfigureAwait(false);
    }, [new DatabasesPart(), new MovesPart(), .. parts]);

    internal Task<(int Code, string Output)> MoveAsync(params string[] options) => Cell.Control.RunAsync(["tenant:move", "acme", .. options]);

    /// <summary>Moves the tenant, and returns the output of a command that must succeed.</summary>
    internal Task<string> ToAsync(string cell) => RunAsync("tenant:move", "acme", $"--to={cell}");

    internal Task<string> BackAsync() => RunAsync("tenant:move", "acme", "--back", "--discard-changes");

    internal async Task<string> RunAsync(params string[] command)
    {
        var (code, output) = await Cell.Control.RunAsync(command).ConfigureAwait(false);
        Assert.True(code == 0, output);
        return output;
    }

    /// <summary>Adds a migration that only the version of this cell has.</summary>
    internal async Task UpgradeAsync(string cell = "cell-b")
    {
        App.Workspace.AddMigration("20990101000000_prices", "alter table items add column price integer not null default 7;", "alter table items drop column price;");
        await DescribeAsync(cell).ConfigureAwait(false);
    }

    /// <summary>Does what <c>cell:switch</c> and the new processes do.</summary>
    internal Task SwitchVersionAsync(string cell, string version) => App.ExecuteAsync($"""
        update framework.cells set version = '{version}', api_url = 'http://{cell}-{version}.internal' where name = '{cell}';
        update framework.cell_instances set version = '{version}' where cell_id = (select id from framework.cells where name = '{cell}')
        """);

    /// <summary>Does what the operator does in <c>cell-b</c> when the move asks for it.</summary>
    internal async Task<string> PrepareAsync()
    {
        await CellApp.WaitAsync(async () => (await App.ExecuteAsync("select 1 from framework.operations where status = 'running' and starts_with(step, 'prepare')").ConfigureAwait(false)).Length > 0).ConfigureAwait(false);
        var id = (await App.ExecuteAsync("select id from framework.tenant_moves where state = 'copying'").ConfigureAwait(false)).Single();
        Use("cell-b");
        // The login gets its right to connect a moment after the step has its name.
        while (true)
        {
            var (code, output) = await App.Workspace.TryRunAsync("cell:prepare", id).ConfigureAwait(false);
            if (code == 0)
                return output;
            Assert.Contains("is not open for cell 'cell-b' yet", output, StringComparison.Ordinal);
            await Task.Delay(TimeSpan.FromMilliseconds(100), CellApp.Token).ConfigureAwait(false);
        }
    }

    /// <summary>Lets every process that starts after this be one of the cell.</summary>
    internal void Use(string cell)
    {
        var address = (cell == "cell-a" ? Cell.Server : serverB).Split(':');
        App.Set("APP_INSTANCE", cell);
        App.Set("TENANCY_DB_HOST", address[0]);
        App.Set("TENANCY_DB_PORT", address[1]);
        App.Set("TENANCY_DB_USERNAME", cell == "cell-a" ? Cell.Login.Name : loginB);
        App.Set("TENANCY_DB_PASSWORD", cell == "cell-a" ? Cell.Login.Password : passwordB);
    }

    /// <summary>Uses the database of the tenant with the login of the cell that serves it.</summary>
    internal async Task<string[]> AskAsync(string sql) =>
        await CellApp.QueryAsync(sql, await AddressAsync().ConfigureAwait(false)).ConfigureAwait(false);

    /// <summary>Gets the connection string that the serving cell uses for the tenant.</summary>
    internal async Task<string> AddressAsync()
    {
        var isOld = await CellAsync().ConfigureAwait(false) == "cell-a";
        var database = await Cell.DatabaseOfAsync("acme").ConfigureAwait(false);
        return isOld ? AddressOf(App.Workspace.Postgres!, database, Cell.Login.Name, Cell.Login.Password) : AddressOf(administratorB, database, loginB, passwordB);
    }

    internal async Task<string> CellAsync() => (await App.ExecuteAsync(
        "select cells.name from framework.tenants inner join framework.cells on cells.id = tenants.cell_id where tenants.code = 'acme'").ConfigureAwait(false)).Single();

    /// <summary>Proves that the tenant is open, that only this cell can reach a database of it, and that no row is lost or doubled.</summary>
    internal async Task AssertServedByAsync(string cell, params string[] items)
    {
        Assert.Equal([$"{cell} True"], await App.ExecuteAsync(
            "select cells.name, tenants.move_id is null from framework.tenants inner join framework.cells on cells.id = tenants.cell_id where tenants.code = 'acme'").ConfigureAwait(false));
        Assert.Empty(await App.ExecuteAsync("select state from framework.tenant_moves where state not in ('done', 'reverted')").ConfigureAwait(false));
        var open = new List<string>();
        foreach (var (administrator, login) in Logins())
        {
            open.AddRange(await CellApp.QueryAsync($"""
                select datname from pg_database
                where starts_with(datname, 'acme_') and pg_get_userbyid(datdba) = '{Cell.Operator.Name}' and datallowconn and has_database_privilege('{login}', oid, 'connect')
                """, administrator).ConfigureAwait(false));
        }

        Assert.Equal([await Cell.DatabaseOfAsync("acme").ConfigureAwait(false)], open);
        Assert.Equal(items.Order(StringComparer.Ordinal), (await AskAsync("select name from items").ConfigureAwait(false)).Order(StringComparer.Ordinal));
    }

    /// <summary>Gets the databases of the tenant on both servers.</summary>
    internal async Task<string[]> DatabasesAsync()
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (administrator, _) in Logins())
        {
            names.UnionWith(await CellApp.QueryAsync(
                $"select datname from pg_database where starts_with(datname, 'acme_') and pg_get_userbyid(datdba) = '{Cell.Operator.Name}'", administrator).ConfigureAwait(false));
        }

        return [.. names];
    }

    /// <summary>Adds a queued and a failed job of the tenant, as a cell writes them.</summary>
    internal async Task AddJobsAsync(string cell, string name, string? job = null) => await App.ExecuteAsync($$"""
        insert into framework.jobs (queue, payload, attempts, available_at, created_at)
        select '{{cell}}:{{name}}', jsonb_build_object('id', gen_random_uuid(), 'job', '{{job ?? JobRegistry.NameOf(typeof(TenantJob))}}', 'queue', '{{name}}', 'data', '{}', 'isolation', id), 0, now(), now() from framework.tenants where code = 'acme';
        insert into framework.failed_jobs (uuid, connection, queue, payload, exception, failed_at)
        select gen_random_uuid(), 'database', '{{cell}}:{{name}}', jsonb_build_object('id', gen_random_uuid(), 'job', '{{job ?? JobRegistry.NameOf(typeof(TenantJob))}}', 'queue', '{{name}}', 'data', '{}', 'isolation', id), 'old', now() from framework.tenants where code = 'acme'
        """).ConfigureAwait(false);

    /// <summary>Lets every control process fail when it begins a step.</summary>
    internal Task FailAtAsync(string step) => App.ExecuteAsync($"""
        create or replace function framework.fail_step() returns trigger language plpgsql as $$
        begin
            if starts_with(new.step, '{step}') and new.step is distinct from old.step then raise exception 'The test stops here.'; end if;
            return new;
        end $$;
        create or replace trigger fail_step before update on framework.operations for each row execute function framework.fail_step()
        """);

    /// <summary>Adds a row in the current tenant, as a request does.</summary>
    internal static Task AddItemAsync(IServiceProvider services, string name) =>
        services.GetRequiredService<IDatabaseConnection>().ExecuteAsync($"insert into items (id, name) values ({Guid.NewGuid().ToString()}, {name})", CellApp.Token);

    /// <summary>Stores what the application says about itself at this moment.</summary>
    private async Task DescribeAsync(params string[] cells)
    {
        var description = await App.Workspace.RunAsync("cell:describe").ConfigureAwait(false);
        foreach (var cell in cells)
        {
            await App.ExecuteAsync($$"""
                update framework.cells
                set description = jsonb_set($json${{description}}$json$::jsonb, '{jobs}', '["{{JobRegistry.NameOf(typeof(TenantJob))}}"]')
                where name = '{{cell}}'
                """).ConfigureAwait(false);
        }
    }

    private async Task StartAsync()
    {
        App.Set("CONTROL_SERVER_NEW", $"postgresql://{Cell.Operator.Name}:{Cell.Operator.Password}@{serverB}");
        await App.AddCellAsync("cell-b").ConfigureAwait(false);
        await App.ExecuteAsync($"update framework.cells set database_login = '{loginB}', database_server = '{serverB}', version_line = '1.1' where name = 'cell-b'").ConfigureAwait(false);
        await Cell.CreateCompleteAsync("acme").ConfigureAwait(false);
        await DescribeAsync("cell-a", "cell-b").ConfigureAwait(false);
        await App.ExecuteAsync("""
            create function framework.follow_routing() returns trigger language plpgsql as $$
            begin
                update framework.cell_instances set seen_revision = new.revision where host = 'host-1';
                return null;
            end $$;
            create trigger follow_routing after update on framework.cell_routing for each row execute function framework.follow_routing();
            insert into framework.cell_instances (id, cell_id, role, host, version, state, heartbeat_at)
            select gen_random_uuid(), cells.id, role, 'host-1', '1.0.0', 'running', now() + interval '1 hour'
            from framework.cells, unnest(array['serve', 'queue', 'schedule']) as role
            union all
            select gen_random_uuid(), null, 'router', 'host-1', '1.0.0', 'running', now() + interval '1 hour'
            """).ConfigureAwait(false);
        await AskAsync("insert into items (id, name) values ('1', 'first')").ConfigureAwait(false);
    }

    private (string Administrator, string Login)[] Logins() => [(App.Workspace.Postgres!, Cell.Login.Name), (administratorB, loginB)];

    private static string AddressOf(string administrator, string database, string login, string password) =>
        new NpgsqlConnectionStringBuilder(administrator) { Database = database, Username = login, Password = password, Pooling = false }.ConnectionString;
}
