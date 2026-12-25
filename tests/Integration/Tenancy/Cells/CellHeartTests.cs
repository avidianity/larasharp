using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Tests.Support.Tenancy;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells;

/// <summary>Follows the routing in the central database, and reports what the process knows and does.</summary>
[Trait("Category", "Integration")]
public sealed class CellHeartTests
{
    private const string Instances = "select role, state, seen_revision, cardinality(busy) from framework.cell_instances";

    private static CancellationToken Token => TenancyWorkspace.Token;

    [DatabaseFact]
    public Task ProcessKnowsItsTenantsBeforeItWorksAndFollowsEachChange() => CellApp.RunInCellAsync(app => app.UseCellAsync("cell-a", async (services, _) =>
    {
        Assert.Equal([$"command running {await RevisionAsync(app).ConfigureAwait(false)} 0"], await app.ExecuteAsync(Instances).ConfigureAwait(false));
        Assert.Equal((TenantAccess.Open, TenantAccess.Elsewhere), await AccessAsync(services).ConfigureAwait(false));

        await app.HoldAsync("aa", "cell-b").ConfigureAwait(false);
        await app.HoldAsync("bb", "cell-a").ConfigureAwait(false);
        Assert.Equal((TenantAccess.Open, TenantAccess.Elsewhere), await AccessAsync(services).ConfigureAwait(false));
        await CellApp.BeatAsync(services).ConfigureAwait(false);
        // The target holds the tenant too, so a request that reaches it early gets the answer to try again.
        Assert.Equal((TenantAccess.Held, TenantAccess.Held), await AccessAsync(services).ConfigureAwait(false));
        Assert.Equal([$"command running {await RevisionAsync(app).ConfigureAwait(false)} 0"], await app.ExecuteAsync(Instances).ConfigureAwait(false));

        await app.AssignAsync("aa", "cell-b").ConfigureAwait(false);
        await app.AssignAsync("bb", "cell-a").ConfigureAwait(false);
        await CellApp.BeatAsync(services).ConfigureAwait(false);
        Assert.Equal((TenantAccess.Elsewhere, TenantAccess.Open), await AccessAsync(services).ConfigureAwait(false));
    }));

    /// <summary>Control reads this row to learn when a tenant is quiet, so the work must be in it as soon as the new revision is.</summary>
    [DatabaseFact]
    public Task ConfirmedRevisionShowsTheWorkThatStartedBefore() => CellApp.RunInCellAsync(app => app.UseCellAsync("cell-a", (services, _) =>
        TenancyWorkspace.InTenantAsync(services, "aa", async _ =>
        {
            await app.HoldAsync("aa", "cell-b").ConfigureAwait(false);
            Assert.DoesNotContain($"command running {await RevisionAsync(app).ConfigureAwait(false)} 1", await app.ExecuteAsync(Instances).ConfigureAwait(false));

            await CellApp.BeatAsync(services).ConfigureAwait(false);

            Assert.Equal([$"command running {await RevisionAsync(app).ConfigureAwait(false)} 1"], await app.ExecuteAsync(Instances).ConfigureAwait(false));
        })));

    [DatabaseFact]
    public Task HeartbeatComesEachSecond() => CellApp.RunInCellAsync(app => app.UseCellAsync("cell-a", async (services, clock) =>
    {
        await app.ExecuteAsync("update framework.cell_instances set heartbeat_at = now() - interval '1 hour'").ConfigureAwait(false);
        await app.HoldAsync("aa", "cell-b").ConfigureAwait(false);
        var confirmed = $"command running {await RevisionAsync(app).ConfigureAwait(false)} 0";
        await CellApp.WaitAsync(async () =>
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            return (await app.ExecuteAsync(Instances).ConfigureAwait(false)).Single() == confirmed;
        }).ConfigureAwait(false);
        Assert.Equal(TenantAccess.Held, (await AccessAsync(services).ConfigureAwait(false)).First);
        Assert.Single(await app.ExecuteAsync("select 1 from framework.cell_instances where heartbeat_at > now() - interval '30 minutes'").ConfigureAwait(false));
    }));

    /// <summary>The clock stands still here, so only the stop itself can cause the heartbeat.</summary>
    [DatabaseFact]
    public Task HeartbeatComesAtOnceWhenTheProcessStops() => CellApp.RunInCellAsync(app => app.UseCellAsync("cell-a", async (services, _) =>
    {
        services.GetRequiredService<IHostApplicationLifetime>().StopApplication();

        await CellApp.WaitAsync(async () => (await app.ExecuteAsync(Instances).ConfigureAwait(false)).Single().StartsWith("command stopping", StringComparison.Ordinal)).ConfigureAwait(false);
    }));

    [DatabaseFact]
    public Task StopDuringAHeartbeatIsReportedAtOnce() => CellApp.RunInCellAsync(app => app.UseCellAsync("cell-a", async (services, clock) =>
    {
        await DelayHeartbeatsAsync(app, async () =>
        {
            await CellApp.WaitAsync(async () =>
            {
                clock.Advance(TimeSpan.FromSeconds(1));
                return (await app.ExecuteAsync("select 1 from pg_stat_activity where datname = current_database() and wait_event_type = 'Lock'").ConfigureAwait(false)).Length > 0;
            }).ConfigureAwait(false);
            services.GetRequiredService<IHostApplicationLifetime>().StopApplication();
            return Task.CompletedTask;
        }).ConfigureAwait(false);

        await CellApp.WaitAsync(async () => (await app.ExecuteAsync(Instances).ConfigureAwait(false)).Single().StartsWith("command stopping", StringComparison.Ordinal)).ConfigureAwait(false);
    }));

    [DatabaseFact]
    public Task ProcessRemovesItselfAndLostOnes() => CellApp.RunInCellAsync(async app =>
    {
        await app.ExecuteAsync("""
            insert into framework.cell_instances (id, cell_id, role, host, version, state, heartbeat_at)
            select gen_random_uuid(), id, 'queue', age, '1', 'running', now() - cast(age as interval)
            from framework.cells, (values ('25 hours'), ('23 hours')) as lost (age)
            """).ConfigureAwait(false);

        await app.UseCellAsync("cell-a", async (_, _) =>
            Assert.Equal(["cell-a 23 hours", "cell-b 23 hours", "cell-b 25 hours"], await LostAsync().ConfigureAwait(false))).ConfigureAwait(false);

        Assert.Empty(await app.ExecuteAsync("select 1 from framework.cell_instances where host not like '%hours'").ConfigureAwait(false));

        Task<string[]> LostAsync() => app.ExecuteAsync("""
            select cells.name, instances.host
            from framework.cell_instances as instances
            inner join framework.cells as cells on cells.id = instances.cell_id
            where instances.host like '%hours'
            order by 1, 2
            """);
    });

    /// <summary>Work that the process could not finish may still write, so its row stays until someone knows that the process ended.</summary>
    [DatabaseFact]
    public Task ProcessThatEndsWithRunningWorkKeepsItsRow() => CellApp.RunInCellAsync(async app =>
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var work = Task.CompletedTask;
        await app.UseCellAsync("cell-a", async (services, _) =>
        {
            var tenant = await TenantGateModule.FindAsync(services, "aa").ConfigureAwait(false);
            var visit = services.GetRequiredService<ITenantGate>().TryEnter(tenant)!;
            work = release.Task.ContinueWith(_ => visit.Dispose(), Token, TaskContinuationOptions.None, TaskScheduler.Default);
        }).ConfigureAwait(false);

        Assert.Equal([$"command stopping {await RevisionAsync(app).ConfigureAwait(false)} 1"], await app.ExecuteAsync(Instances).ConfigureAwait(false));
        release.SetResult();
        await work.ConfigureAwait(false);
    });

    /// <summary>A process without the central database soon takes no new work, because another cell may get its tenants. It warns once, and works again later.</summary>
    [DatabaseFact]
    public async Task LostCentralDatabaseStopsNewWorkUntilItIsBack()
    {
        using var log = new CellLog();
        await CellApp.RunInCellAsync(app => app.UseCellAsync("cell-a", async (services, clock) =>
        {
            var database = new NpgsqlConnectionStringBuilder(app.Workspace.Postgres).Database!;
            var tenant = await TenantGateModule.FindAsync(services, "aa").ConfigureAwait(false);
            await SetConnectionsAsync(app, database, isAllowed: false).ConfigureAwait(false);
            await CellApp.WaitAsync(() =>
            {
                clock.Advance(TimeSpan.FromSeconds(1));
                return Task.FromResult(log.Entries.Count > 0);
            }).ConfigureAwait(false);
            for (var beat = 0; beat < 3; beat++)
                await Assert.ThrowsAnyAsync<Exception>(() => CellApp.BeatAsync(services)).ConfigureAwait(false);
            var gate = services.GetRequiredService<ITenantGate>();
            using (var work = gate.TryEnter(tenant))
            {
                Assert.NotNull(work);
                clock.Advance(CellGate.Lease);
                Assert.Equal(TenantAccess.Held, gate.Check(tenant));
                Assert.Null(gate.TryEnter(tenant));
            }

            await SetConnectionsAsync(app, database, isAllowed: true).ConfigureAwait(false);
            await app.AssignAsync("aa", "cell-b").ConfigureAwait(false);
            await CellApp.WaitAsync(() =>
            {
                clock.Advance(TimeSpan.FromSeconds(1));
                // The gate changes before the heartbeat ends, and only its end writes the second entry.
                return Task.FromResult(gate.Check(tenant) == TenantAccess.Elsewhere && log.Entries.Count > 1);
            }).ConfigureAwait(false);
        }, log)).ConfigureAwait(true);

        Assert.Equal(
            [
                "Warning Cell cell-a cannot reach the central database. It takes no new work for tenants 15 seconds after the last answer, and tries again every second.",
                "Information Cell cell-a reaches the central database again.",
            ],
            log.Entries);
    }

    /// <summary>The heartbeat alone proves nothing, because the database may already have given the tenant to another cell.</summary>
    [DatabaseFact]
    public Task ProcessThatWasSilentReadsItsTenantsBeforeItWorksAgain() => CellApp.RunInCellAsync(app => app.UseCellAsync("cell-a", async (services, clock) =>
    {
        var gate = services.GetRequiredService<ITenantGate>();
        var tenant = await TenantGateModule.FindAsync(services, "aa").ConfigureAwait(false);
        await app.ExecuteAsync("alter table framework.tenants rename to hidden").ConfigureAwait(false);
        await app.ChangeRoutingAsync("select 1").ConfigureAwait(false);
        clock.Advance(CellGate.Lease);

        await Assert.ThrowsAnyAsync<Exception>(() => CellApp.BeatAsync(services)).ConfigureAwait(false);
        Assert.Equal(TenantAccess.Held, gate.Check(tenant));

        await app.ExecuteAsync("alter table framework.hidden rename to tenants").ConfigureAwait(false);
        await CellApp.BeatAsync(services).ConfigureAwait(false);
        Assert.Equal(TenantAccess.Open, gate.Check(tenant));
    }));

    /// <summary>The database wrote its time during the heartbeat, so the time of the process must start before it.</summary>
    [DatabaseFact]
    public Task SlowHeartbeatDoesNotAllowMoreTime() => CellApp.RunInCellAsync(app => app.UseCellAsync("cell-a", async (services, clock) =>
    {
        var duration = TimeSpan.FromMilliseconds(500);
        var gate = services.GetRequiredService<ITenantGate>();
        var tenant = await TenantGateModule.FindAsync(services, "aa").ConfigureAwait(false);
        await DelayHeartbeatsAsync(app, () =>
        {
            var beat = CellApp.BeatAsync(services);
            clock.Advance(duration);
            return Task.FromResult(beat);
        }).ConfigureAwait(false);

        await DelayHeartbeatsAsync(app, () =>
        {
            clock.Advance(CellGate.Lease - duration - TimeSpan.FromTicks(1));
            Assert.Equal(TenantAccess.Open, gate.Check(tenant));
            clock.Advance(TimeSpan.FromTicks(1));
            Assert.Equal(TenantAccess.Held, gate.Check(tenant));
            return Task.FromResult(Task.CompletedTask);
        }).ConfigureAwait(false);
    }));

    /// <summary>Two machines can have the same host name, so each process has its own row and confirms for itself.</summary>
    [DatabaseFact]
    public Task EachProcessOfACellConfirmsForItself() => CellApp.RunInCellAsync(app => app.UseCellAsync("cell-a", (first, _) => app.UseCellAsync("cell-a", async (second, _) =>
    {
        var before = await RevisionAsync(app).ConfigureAwait(false);
        await TenancyWorkspace.InTenantAsync(second, "aa", async _ =>
        {
            await app.HoldAsync("aa", "cell-b").ConfigureAwait(false);
            await CellApp.BeatAsync(first).ConfigureAwait(false);
            Assert.Equal([$"command running {before} 0", $"command running {await RevisionAsync(app).ConfigureAwait(false)} 0"], await InstancesAsync().ConfigureAwait(false));

            await CellApp.BeatAsync(second).ConfigureAwait(false);
            Assert.Equal([$"command running {await RevisionAsync(app).ConfigureAwait(false)} 0", $"command running {await RevisionAsync(app).ConfigureAwait(false)} 1"], await InstancesAsync().ConfigureAwait(false));
        }).ConfigureAwait(false);

        Task<string[]> InstancesAsync() => app.ExecuteAsync($"{Instances} order by seen_revision = '{before}' desc, cardinality(busy)");
    })));

    [DatabaseFact]
    public Task MissingRoutingRowIsNamed() => CellApp.RunInCellAsync(app => app.UseCellAsync("cell-a", async (services, _) =>
    {
        await app.ExecuteAsync("delete from framework.cell_routing").ConfigureAwait(false);

        var error = await Assert.ThrowsAsync<TenancyException>(() => CellApp.BeatAsync(services)).ConfigureAwait(false);

        Assert.Equal(
            "Table 'framework.cell_routing' has no row. Restore the central database, or run: insert into framework.cell_routing default values",
            error.Message);
    }));

    /// <summary>
    /// A failover can lose the change that a process already read, together with the row of the process.
    /// With numbers the next change would get the number of the lost one, and the process would keep the lost tenants.
    /// </summary>
    [DatabaseFact]
    public Task AProcessThatSawALostChangeReadsTheNextOne() => CellApp.RunInCellAsync(app => app.UseCellAsync("cell-a", async (services, _) =>
    {
        var before = await RevisionAsync(app).ConfigureAwait(false);
        await app.ChangeRoutingAsync("update framework.tenants set status = status").ConfigureAwait(false);
        await CellApp.BeatAsync(services).ConfigureAwait(false);
        await app.ExecuteAsync($"update framework.cell_routing set revision = '{before}'; update framework.cell_instances set seen_revision = '{before}'").ConfigureAwait(false);

        await app.HoldAsync("aa", "cell-b").ConfigureAwait(false);
        await CellApp.BeatAsync(services).ConfigureAwait(false);

        var tenant = await TenantGateModule.FindAsync(services, "aa").ConfigureAwait(false);
        Assert.Equal(TenantAccess.Held, services.GetRequiredService<ITenantGate>().Check(tenant));
    }));

    private static async Task<string> RevisionAsync(CellApp app) => (await app.ExecuteAsync("select revision from framework.cell_routing").ConfigureAwait(false)).Single();

    private static async Task<(TenantAccess First, TenantAccess Second)> AccessAsync(IServiceProvider services)
    {
        var gate = services.GetRequiredService<ITenantGate>();
        return (
            gate.Check(await TenantGateModule.FindAsync(services, "aa").ConfigureAwait(false)),
            gate.Check(await TenantGateModule.FindAsync(services, "bb").ConfigureAwait(false)));
    }

    /// <summary>Takes the central database away from everyone, or gives it back. The test itself must not use a connection again that this ended.</summary>
    private static async Task SetConnectionsAsync(CellApp app, string database, bool isAllowed)
    {
        var sql = $"alter database {database} allow_connections {isAllowed}; select pg_terminate_backend(pid) from pg_stat_activity where datname = '{database}'";
        await CellApp.QueryAsync(sql, app.ServerOf("postgres")).ConfigureAwait(false);
        using var ended = new NpgsqlConnection(app.Workspace.Postgres);
        NpgsqlConnection.ClearPool(ended);
    }

    /// <summary>The heartbeats wait while the action runs, and the returned one must end after it.</summary>
    private static async Task DelayHeartbeatsAsync(CellApp app, Func<Task<Task>> action)
    {
        Task beat;
        var connection = await app.LockAsync("framework.cell_instances").ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
            beat = await action().ConfigureAwait(false);

        await beat.ConfigureAwait(false);
    }
}
