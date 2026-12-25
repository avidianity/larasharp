using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Tests.Support.Tenancy;
using Npgsql;
using System.Globalization;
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

    /// <summary>The process takes no new work after 15 seconds, so a dead connection must be replaced long before.</summary>
    [DatabaseFact]
    public Task DeadConnectionIsReplacedBeforeTheCellCloses() => CellApp.RunInCellAsync(async app =>
    {
        var server = new NpgsqlConnectionStringBuilder(app.Workspace.Postgres);
        var proxy = new StallingProxy(server.Host!, server.Port);
        await using var lifetime = proxy.ConfigureAwait(false);
        app.Set("DB_HOST", "127.0.0.1");
        app.Set("DB_PORT", proxy.Port.ToString(CultureInfo.InvariantCulture));
        await app.UseCellAsync("cell-a", async (services, clock) =>
        {
            var tenant = await TenantGateModule.FindAsync(services, "aa").ConfigureAwait(false);
            await proxy.StallAsync().ConfigureAwait(false);
            var startedAt = TimeProvider.System.GetTimestamp();

            await Assert.ThrowsAnyAsync<Exception>(() => CellApp.BeatAsync(services).WaitAsync(TimeSpan.FromSeconds(20), CellApp.Token)).ConfigureAwait(false);
            await CellApp.BeatAsync(services).ConfigureAwait(false);

            Assert.InRange(TimeProvider.System.GetElapsedTime(startedAt), TimeSpan.Zero, TimeSpan.FromSeconds(10));
            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(TenantAccess.Open, services.GetRequiredService<ITenantGate>().Check(tenant));
        }).ConfigureAwait(false);
    });
}
