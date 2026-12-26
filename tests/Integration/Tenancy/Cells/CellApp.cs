using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Tests.Integration.Tenancy.Jobs;
using Larasharp.Tests.Support.Database;
using Larasharp.Tests.Support.Http;
using Larasharp.Tests.Support.Tenancy;
using Npgsql;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells;

/// <summary>An application with the Cells package on PostgreSQL. The test writes what the control tools will write later.</summary>
internal sealed class CellApp(TenancyWorkspace workspace)
{
    internal static readonly string Environment =
        $"APP_MULTI_SERVER=true\nQUEUE_CONNECTION=database\nCACHE_STORE=database\nMAINTENANCE_DRIVER=cache\nFILESYSTEM_SHARED=true\nFILESYSTEM_KEY={new string('f', 64)}\nJWT_SECRET={new string('k', 48)}";

    internal static CancellationToken Token => TenancyWorkspace.Token;

    internal TenancyWorkspace Workspace => workspace;

    /// <summary>Runs a test on an application with the tables of the cells, but without a cell.</summary>
    internal static Task RunAsync(Func<CellApp, Task> test, params IServiceProviderModule[] modules) => TenancyDrivers.RunCopyAsync(
        "cells",
        InstallAsync,
        workspace => test(new CellApp(workspace)),
        Environment,
        [new CellsTenancyServiceProvider(), .. modules]);

    /// <summary>Runs a test on an application that installed the package itself, for tests of the installation.</summary>
    internal static Task RunInstalledAsync(Func<CellApp, Task> test) => TemplateDatabase.RunFreshAsync(
        System.Environment.GetEnvironmentVariable("TEST_DATABASE_URL")!,
        async url =>
        {
            var workspace = await InstallAsync(url).ConfigureAwait(false);
            await using var lifetime = workspace.ConfigureAwait(false);
            await test(new CellApp(workspace)).ConfigureAwait(false);
        },
        Token);

    /// <summary>Runs a test in cell <c>cell-a</c>, which serves tenant <c>aa</c>. Cell <c>cell-b</c> serves <c>bb</c>.</summary>
    internal static Task RunInCellAsync(Func<CellApp, Task> test, params IServiceProviderModule[] modules) => RunAsync(async app =>
    {
        await app.Workspace.CreateTenantsAsync("aa", "bb").ConfigureAwait(false);
        await app.AddCellAsync("cell-a").ConfigureAwait(false);
        await app.AddCellAsync("cell-b").ConfigureAwait(false);
        await app.AssignAsync("aa", "cell-a").ConfigureAwait(false);
        await app.AssignAsync("bb", "cell-b").ConfigureAwait(false);
        app.Set("APP_INSTANCE", "cell-a");
        await test(app).ConfigureAwait(false);
    }, modules);

    /// <summary>Changes a setting for every process that starts after this.</summary>
    internal void Set(string name, string value) => File.AppendAllText(workspace.PathOf(".env"), $"{name}={value}\n");

    /// <summary>The database cache uses the database before the cells do, and needs the right to create its table.</summary>
    internal void UseRedisCache()
    {
        Set("CACHE_STORE", "redis");
        Set("REDIS_CONNECTION", System.Environment.GetEnvironmentVariable("DRIVER_REDIS")!);
    }

    internal Task AddCellAsync(string name, string status = "active") => ExecuteAsync(
        $"insert into framework.cells (id, name, version_line, version, api_url, database_login, status) values (gen_random_uuid(), '{name}', '1.0', '1.0.0', 'http://{name}', '{name}', '{status}')");

    /// <summary>Gives a tenant to a cell, which ends any move.</summary>
    internal Task AssignAsync(string code, string cell) => ChangeRoutingAsync($"""
        update framework.tenant_moves set state = 'done', switched_at = now(), finished_at = now()
        where state in ('closing', 'copying', 'switched') and tenant_id = (select id from framework.tenants where code = '{code}');
        update framework.tenants set move_id = null, cell_id = (select id from framework.cells where name = '{cell}') where code = '{code}'
        """);

    /// <summary>Starts a move, so the tenant is held, and returns the id of the move.</summary>
    internal async Task<Guid> HoldAsync(string code, string target, string state = "closing", string? database = null)
    {
        var id = Guid.CreateVersion7();
        await ChangeRoutingAsync($"""
            insert into framework.operations (id, action, input, requested_by) values ('{id}', 'tenant.move', '{"{}"}', 'test');
            insert into framework.tenant_moves
                (id, tenant_id, source_cell_id, target_cell_id, operation_id, source_database, target_database, state, requested_by)
            select '{id}', tenants.id, tenants.cell_id, cells.id, '{id}', tenants.database_name, '{database ?? "copy"}', '{state}', 'test'
            from framework.tenants, framework.cells where tenants.code = '{code}' and cells.name = '{target}';
            update framework.tenants set move_id = '{id}' where code = '{code}'
            """).ConfigureAwait(false);
        return id;
    }

    internal Task ChangeRoutingAsync(string sql) =>
        ExecuteAsync($"begin; {sql}; update framework.cell_routing set revision = gen_random_uuid(); commit");

    internal Task<string[]> ExecuteAsync(string sql) => QueryAsync(sql, workspace.Postgres!);

    /// <summary>Runs SQL without the application, and returns each row as text.</summary>
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Only tests write this SQL.")]
    internal static async Task<string[]> QueryAsync(string sql, string server)
    {
        var connection = new NpgsqlConnection(server);
        await using var lifetime = connection.ConfigureAwait(false);
        await connection.OpenAsync(Token).ConfigureAwait(false);
        using var command = new NpgsqlCommand(sql, connection);
        var reader = await command.ExecuteReaderAsync(Token).ConfigureAwait(false);
        await using var readerLifetime = reader.ConfigureAwait(false);
        List<string> rows = [];
        while (await reader.ReadAsync(Token).ConfigureAwait(false))
            rows.Add(string.Join(' ', Enumerable.Range(0, reader.FieldCount).Select(column => reader.IsDBNull(column) ? "null" : Convert.ToString(reader.GetValue(column), CultureInfo.InvariantCulture))));
        return [.. rows];
    }

    /// <summary>Lets everyone else wait for a table of the central database until the returned connection closes.</summary>
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Only tests write this SQL.")]
    internal async Task<NpgsqlConnection> LockAsync(string table)
    {
        var connection = new NpgsqlConnection(ServerOf(new NpgsqlConnectionStringBuilder(workspace.Postgres).Database!));
        await connection.OpenAsync(Token).ConfigureAwait(false);
        using var command = new NpgsqlCommand($"begin; lock table {table}", connection);
        await command.ExecuteNonQueryAsync(Token).ConfigureAwait(false);
        return connection;
    }

    /// <summary>Gets the connection string of another database or login on the same server.</summary>
    internal string ServerOf(string database, string? user = null, string? password = null)
    {
        var settings = new NpgsqlConnectionStringBuilder(workspace.Postgres) { Database = database, Pooling = false };
        if (user is not null)
            (settings.Username, settings.Password) = (user, password);
        return settings.ConnectionString;
    }

    /// <summary>Starts a process of a cell that has jobs and scheduled tasks, with the clock of the test.</summary>
    internal Task UseQueueAsync(string cell, Func<TenantQueue, Task> test, params IServiceProviderModule[] modules)
    {
        Set("APP_INSTANCE", cell);
        return TenantQueue.UseAsync(workspace, test, modules);
    }

    /// <summary>Reads the routing now, instead of with the next heartbeat.</summary>
    internal static Task BeatAsync(IServiceProvider services) => services.GetRequiredService<CellHeart>().BeatAsync(Token);

    /// <summary>Starts the application in a cell with the clock of the test, so its heartbeat comes only when the test asks for it.</summary>
    internal async Task UseCellAsync(string cell, Func<IServiceProvider, ManualTime, Task> action, params IServiceProviderModule[] modules)
    {
        Set("APP_INSTANCE", cell);
        var time = new ManualTimeModule();
        await workspace.UseAsync(services => action(services, time.Clock), [time, .. modules]).ConfigureAwait(false);
    }

    private static async Task<TenancyWorkspace> InstallAsync(string url)
    {
        var workspace = await TenancyWorkspace.CreateAsync(url, Environment, new CellsTenancyServiceProvider()).ConfigureAwait(false);
        await workspace.RunAsync("cell:install").ConfigureAwait(false);
        await workspace.RunAsync("migrate").ConfigureAwait(false);
        return workspace;
    }

    /// <summary>Fails with an assertion, because the host takes a cancellation after the stop for a normal end.</summary>
    internal static async Task WaitAsync(Func<Task<bool>> condition)
    {
        var startedAt = TimeProvider.System.GetTimestamp();
        while (!await condition().ConfigureAwait(false))
        {
            Assert.True(TimeProvider.System.GetElapsedTime(startedAt) < TimeSpan.FromSeconds(30), "The condition did not become true in 30 seconds.");
            await Task.Delay(TimeSpan.FromMilliseconds(20), Token).ConfigureAwait(false);
        }
    }
}
