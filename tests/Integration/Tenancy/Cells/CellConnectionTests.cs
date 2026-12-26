using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells;

/// <summary>The heartbeat must not depend on the other work of the process, and must not wait for a connection that is dead.</summary>
[Trait("Category", "Integration")]
public sealed class CellConnectionTests
{
    /// <summary>A process with slow queries is not a lost process, so it must not refuse its tenants.</summary>
    [DatabaseFact]
    public Task HeartbeatWorksWhileOtherQueriesUseEveryConnection() => CellApp.RunInCellAsync(async app =>
    {
        app.Set("DB_MAX_POOL_SIZE", "2");
        await app.UseCellAsync("cell-a", async (services, _) =>
        {
            var pool = services.GetRequiredService<IDatabaseManager>().CentralConnection().WriteSource;
            var first = await pool.OpenConnectionAsync(CellApp.Token).ConfigureAwait(false);
            await using var firstLifetime = first.ConfigureAwait(false);
            var second = await pool.OpenConnectionAsync(CellApp.Token).ConfigureAwait(false);
            await using var secondLifetime = second.ConfigureAwait(false);

            await CellApp.BeatAsync(services).WaitAsync(TimeSpan.FromSeconds(10), CellApp.Token).ConfigureAwait(false);
        }).ConfigureAwait(false);
    });

    /// <summary>A command such as 'cell:prepare' runs while its tenant is closed, so one slow connection must not end it.</summary>
    [DatabaseFact]
    public Task CommandTriesASlowFirstConnectionAgain() => CellApp.RunInCellAsync(async app =>
    {
        app.UseRedisCache();
        var proxy = StallingProxy.For(app);
        await using var lifetime = proxy.ConfigureAwait(false);
        proxy.DelayNext(TimeSpan.FromSeconds(4));

        await app.UseCellAsync("cell-a", static (services, _) =>
            TenancyWorkspace.InTenantAsync(services, "aa", static _ => Task.CompletedTask)).ConfigureAwait(false);
    });

    /// <summary>A long-running process stops instead, and its supervisor starts it again.</summary>
    [DatabaseFact]
    public Task CommandTriesAConnectionAgainThatClosedWhileItOpened() => CellApp.RunInCellAsync(async app =>
    {
        app.UseRedisCache();
        var openings = new ClosedOpenings(2, isCentral: false);

        await app.UseCellAsync("cell-a", static (services, _) =>
            TenancyWorkspace.InTenantAsync(services, "aa", static _ => Task.CompletedTask), openings).ConfigureAwait(false);

        Assert.Equal(0, openings.Left);
    });

    /// <summary>A move ends every session of the old database. After a way back, the first visitor must not get such a dead connection.</summary>
    [DatabaseFact]
    public Task TenantThatComesBackMeetsNoDeadConnection() => CellApp.RunInCellAsync(app => app.UseCellAsync("cell-a", async (services, _) =>
    {
        await TenancyWorkspace.InTenantAsync(services, "aa", ReadAsync).ConfigureAwait(false);
        await app.HoldAsync("aa", "cell-b").ConfigureAwait(false);
        await CellApp.BeatAsync(services).ConfigureAwait(false);
        await app.ExecuteAsync($"select pg_terminate_backend(pid) from pg_stat_activity where datname = '{app.Workspace.DatabaseName("aa")}'").ConfigureAwait(false);

        await app.AssignAsync("aa", "cell-a").ConfigureAwait(false);
        await CellApp.BeatAsync(services).ConfigureAwait(false);

        await TenancyWorkspace.InTenantAsync(services, "aa", ReadAsync).ConfigureAwait(false);

        static Task ReadAsync(IServiceProvider scoped) => scoped.GetRequiredService<IDatabaseConnection>().ScalarAsync<int>(SqlQuery.Raw("select 1"), CellApp.Token);
    }));

    /// <summary>The process takes no new work after 15 seconds, so a dead connection must be replaced long before.</summary>
    [DatabaseFact]
    public Task DeadConnectionIsReplacedBeforeTheCellCloses() => CellApp.RunInCellAsync(async app =>
    {
        var proxy = StallingProxy.For(app);
        await using var lifetime = proxy.ConfigureAwait(false);
        await app.UseCellAsync("cell-a", async (services, clock) =>
        {
            var tenant = await TenantGateModule.FindAsync(services, "aa").ConfigureAwait(false);
            await proxy.StallAsync().ConfigureAwait(false);
            var startedAt = TimeProvider.System.GetTimestamp();

            await Assert.ThrowsAnyAsync<Exception>(() => CellApp.BeatAsync(services).WaitAsync(TimeSpan.FromSeconds(20), CellApp.Token)).ConfigureAwait(false);
            // A busy machine can miss the limit for a new connection as well. The process then tries again, as here, until its time is over.
            while (await Record.ExceptionAsync(() => CellApp.BeatAsync(services)).ConfigureAwait(false) is not null)
                Assert.InRange(TimeProvider.System.GetElapsedTime(startedAt), TimeSpan.Zero, CellGate.Lease);

            Assert.InRange(TimeProvider.System.GetElapsedTime(startedAt), TimeSpan.Zero, CellGate.Lease);
            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(TenantAccess.Open, services.GetRequiredService<ITenantGate>().Check(tenant));
        }).ConfigureAwait(false);
    });
}
