using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy.Servers;
using Larasharp.Framework.Tenancy.Tenants;
using Npgsql;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control;

/// <summary>Cell <c>cell-a</c> and the control tool, each with a login of its own that has only the documented rights.</summary>
internal sealed class ControlledCell : IAsyncDisposable
{
    private const int HoldKey = 4711;

    private ControlledCell(CellApp app, CellLogin operatorLogin, CellLogin login, StallingProxy proxy, IServiceProviderModule[] parts)
    {
        (App, Operator, Login, Proxy) = (app, operatorLogin, login, proxy);
        Control = new ControlApp(app, [new TenantsPart(), new ServersPart(), .. parts]);
    }

    internal CellApp App { get; }

    internal ControlApp Control { get; }

    /// <summary>Gets the login of the control tool. It is no superuser.</summary>
    internal CellLogin Operator { get; }

    /// <summary>Gets the login of the cell.</summary>
    internal CellLogin Login { get; }

    /// <summary>Gets the network between the control tool and the server of the tenant databases.</summary>
    internal StallingProxy Proxy { get; }

    internal string Server => $"127.0.0.1:{Proxy.Port}";

    internal static Task RunAsync(Func<ControlledCell, Task> test, params IServiceProviderModule[] parts) => CellApp.RunAsync(async app =>
    {
        var operatorLogin = await CellLogin.CreateAsync(app).ConfigureAwait(false);
        await using var operatorLifetime = operatorLogin.ConfigureAwait(false);
        var login = await CellLogin.CreateAsync(app).ConfigureAwait(false);
        await using var loginLifetime = login.ConfigureAwait(false);
        await app.ExecuteAsync($"alter role {operatorLogin.Name} createdb createrole; grant {login.Name} to {operatorLogin.Name} with admin false, inherit true, set true").ConfigureAwait(false);

        var address = new NpgsqlConnectionStringBuilder(app.Workspace.Postgres);
        var cell = new ControlledCell(app, operatorLogin, login, new StallingProxy(address.Host!, address.Port), parts);
        await using var lifetime = cell.ConfigureAwait(false);
        await app.AddCellAsync("cell-a").ConfigureAwait(false);
        await app.ExecuteAsync($$$"""
            update framework.cells set database_server = '{{{cell.Server}}}', database_login = '{{{login.Name}}}', description = '{"version":"1.0.0","keys":{"APP_KEY":["one"]}}'
            """).ConfigureAwait(false);
        app.Set("CONTROL_SERVER_TENANTS", $"postgresql://{operatorLogin.Name}:{operatorLogin.Password}@{cell.Server}");
        app.Set("TENANCY_DB_HOST", "127.0.0.1");
        app.Set("TENANCY_DB_PORT", cell.Proxy.Port.ToString(CultureInfo.InvariantCulture));
        app.Set("TENANCY_DB_USERNAME", login.Name);
        app.Set("TENANCY_DB_PASSWORD", login.Password);
        app.Set("APP_INSTANCE", "cell-a");
        await test(cell).ConfigureAwait(false);
    });

    internal Task<(int Code, string Output)> CreateAsync(string code, params string[] options) =>
        Control.RunAsync(["tenant:create", code, "--cell=cell-a", .. options]);

    /// <summary>Creates a tenant and lets the cell finish it.</summary>
    internal async Task CreateCompleteAsync(string code)
    {
        var (exitCode, output) = await CreateAsync(code).ConfigureAwait(false);
        Assert.True(exitCode == 0, output);
        await App.Workspace.RunAsync("tenant:create", code).ConfigureAwait(false);
    }

    internal async Task<string> DatabaseOfAsync(string code) =>
        (await App.ExecuteAsync($"select database_name from framework.tenants where code = '{code}'").ConfigureAwait(false)).Single();

    /// <summary>Gets the databases of all attempts for a tenant. A second attempt uses another name.</summary>
    internal Task<string[]> DatabasesAsync(string code) => App.ExecuteAsync(
        $"select datname from pg_database where pg_get_userbyid(datdba) = '{Operator.Name}' and starts_with(datname, '{code.Replace('-', '_')}_')");

    internal async Task<string> OperationAsync(string status) =>
        (await App.ExecuteAsync($"select id from framework.operations where status = '{status}'").ConfigureAwait(false)).Single();

    /// <summary>Gets the newest operation, which must have the status.</summary>
    internal async Task<string> LastOperationAsync(string status = "done")
    {
        var last = (await App.ExecuteAsync("select id || ' ' || status from framework.operations order by id desc limit 1").ConfigureAwait(false)).Single().Split(' ');
        Assert.Equal(status, last[1]);
        return last[0];
    }

    /// <summary>Stops every control process just before a step, or before the end with <c>end</c>, until the returned connection closes.</summary>
    internal async Task<NpgsqlConnection> HoldAsync(string step)
    {
        var condition = step == "end" ? "new.status in ('done', 'cancelled')" : $"starts_with(new.step, '{step}') and new.step is distinct from old.step";
        await App.ExecuteAsync($"""
            create or replace function framework.hold_step() returns trigger language plpgsql as $$
            begin
                if {condition} then perform pg_advisory_xact_lock({HoldKey}); end if;
                return new;
            end $$;
            create or replace trigger hold_step before update on framework.operations for each row execute function framework.hold_step()
            """).ConfigureAwait(false);
        var hold = new NpgsqlConnection(App.ServerOf(new NpgsqlConnectionStringBuilder(App.Workspace.Postgres).Database!));
        await hold.OpenAsync(CellApp.Token).ConfigureAwait(false);
        using var command = new NpgsqlCommand("select pg_advisory_lock($1)", hold) { Parameters = { new() { Value = (long)HoldKey } } };
        await command.ExecuteNonQueryAsync(CellApp.Token).ConfigureAwait(false);
        return hold;
    }

    internal async Task<bool> IsHeldAsync() => (await App.ExecuteAsync(
        $"select 1 from pg_locks where locktype = 'advisory' and objid = {HoldKey.ToString(CultureInfo.InvariantCulture)} and not granted and database = (select oid from pg_database where datname = current_database())").ConfigureAwait(false)).Length > 0;

    public ValueTask DisposeAsync() => Proxy.DisposeAsync();
}
