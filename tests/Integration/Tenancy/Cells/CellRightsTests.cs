using Larasharp.Framework.Scheduling.Contracts;
using Larasharp.Tests.Support.Tenancy;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells;

/// <summary>Runs a cell with a login that cannot change which cell a tenant belongs to.</summary>
[Trait("Category", "Integration")]
public sealed class CellRightsTests
{
    /// <summary>These are all rights that a cell needs on the tables of the cells and tenants. The guide lists the same.</summary>
    private const string Grants = """
        grant usage on schema framework to {0};
        grant select, insert, update, delete on framework.jobs, framework.failed_jobs, framework.job_batches,
            framework.job_atomics, framework.revoked_tokens to {0};
        grant select on framework.cells, framework.cell_routing, framework.tenant_moves, framework.tenants to {0};
        grant update (status, updated_at) on framework.tenants to {0};
        grant select, insert, delete on framework.tenant_hostnames to {0};
        grant select, insert, update (expires_at), delete on framework.tenant_keys to {0};
        grant select, insert, update, delete on framework.cell_instances, framework.tenant_missed_tasks to {0}
        """;

    [DatabaseFact]
    public Task CellWorksWithoutTheRightToMoveTenants() => CellApp.RunInCellAsync(async app =>
    {
        var login = await CellLogin.CreateAsync(app).ConfigureAwait(false);
        await using var lifetime = login.ConfigureAwait(false);
        await app.ExecuteAsync(Grants.Replace("{0}", login.Name, StringComparison.Ordinal)).ConfigureAwait(false);
        var central = new NpgsqlConnectionStringBuilder(app.Workspace.Postgres);
        // The database cache creates its table itself, so only one login can own it. Cells with their own logins share Redis.
        app.UseRedisCache();
        app.Set("TENANCY_DB_USERNAME", central.Username!);
        app.Set("TENANCY_DB_PASSWORD", central.Password!);
        app.Set("DB_USERNAME", login.Name);
        app.Set("DB_PASSWORD", login.Password);

        await app.Workspace.RunAsync("queue:work", "--stop-when-empty").ConfigureAwait(false);
        await app.Workspace.RunAsync("tenant:pause", "aa").ConfigureAwait(false);
        await app.Workspace.RunAsync("tenant:resume", "aa").ConfigureAwait(false);
        await app.Workspace.RunAsync("tenant:hostname", "aa", "--add=new.example.com").ConfigureAwait(false);
        await TenantKeyOutput.CreateAsync(app.Workspace, "aa", "webhook").ConfigureAwait(false);
        await app.Workspace.RunAsync("tenant:key", "aa", "--replace=webhook", "--keep-days=0").ConfigureAwait(false);
        await app.UseCellAsync("cell-a", async (services, clock) =>
        {
            var missed = services.GetRequiredService<IMissedTasks>();
            var tenant = (await TenantGateModule.FindAsync(services, "aa").ConfigureAwait(false)).Id.ToString("D");
            await missed.AddAsync(tenant, "report", clock.GetUtcNow(), CellApp.Token).ConfigureAwait(false);
            Assert.Single(await missed.ListAsync(CellApp.Token).ConfigureAwait(false));
            Assert.NotNull(await missed.TakeAsync(tenant, "report", CellApp.Token).ConfigureAwait(false));
        }).ConfigureAwait(false);
        Assert.Empty(await app.ExecuteAsync("select id from framework.cell_instances").ConfigureAwait(false));

        var server = app.ServerOf(central.Database!, login.Name, login.Password);
        foreach (var change in (string[])
            [
                "update framework.tenants set cell_id = null",
                "update framework.tenants set move_id = null",
                "update framework.tenants set database_name = 'other'",
                "update framework.cell_routing set revision = gen_random_uuid()",
                "update framework.tenant_moves set state = 'done'",
                "update framework.cells set status = 'retired'",
            ])
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => CellApp.QueryAsync(change, server)).ConfigureAwait(false);
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
        }

        await app.ExecuteAsync($"revoke select on framework.cells from {login.Name}").ConfigureAwait(false);
        var (exitCode, output) = await app.Workspace.TryRunAsync("queue:work", "--stop-when-empty").ConfigureAwait(false);
        Assert.NotEqual(0, exitCode);
        Assert.Contains("The database login of cell 'cell-a' has no rights on the tables of the cells. Grant them, and start again.", output, StringComparison.Ordinal);
    });
}
