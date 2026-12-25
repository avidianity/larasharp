using Larasharp.Framework.Tenancy.Router;
using Larasharp.Tests.Support.Http;
using Larasharp.Tests.Support.Tenancy;
using Npgsql;
using System.Diagnostics;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Router;

/// <summary>Follows the routes in the central database, and reports what the router uses.</summary>
[Trait("Category", "Integration")]
public sealed class RouterHeartTests
{
    private const string Rows = "select state, seen_revision from framework.cell_instances where role = 'router' order by started_at";
    private const string Revision = "select revision from framework.cell_routing";

    /// <summary>Control reads the revision to learn that no router sends requests to the old cell, so the router must use it first.</summary>
    [DatabaseFact]
    public Task RevisionIsReportedOnlyAfterTheRouterUsesIt() => CellApp.RunInCellAsync(async app =>
    {
        var router = await StartAsync(app).ConfigureAwait(false);
        await using var lifetime = router.ConfigureAwait(false);
        var old = (await app.ExecuteAsync(Rows).ConfigureAwait(false)).Single();
        Assert.Equal("running " + (await app.ExecuteAsync(Revision).ConfigureAwait(false)).Single(), old);

        // Another transaction holds the row of the router, so it can read the new routes but not confirm them.
        var holder = new NpgsqlConnection(app.Workspace.Postgres);
        await using (holder.ConfigureAwait(false))
        {
            await holder.OpenAsync(CellApp.Token).ConfigureAwait(false);
            using var hold = new NpgsqlCommand("begin; select id from framework.cell_instances for update", holder);
            await hold.ExecuteNonQueryAsync(CellApp.Token).ConfigureAwait(false);
            await app.AssignAsync("aa", "cell-b").ConfigureAwait(false);
            var expected = Guid.Parse((await app.ExecuteAsync(Revision).ConfigureAwait(false)).Single());
            await CellApp.WaitAsync(() => Task.FromResult(router.Table.Last!.Revision == expected)).ConfigureAwait(false);

            Assert.Equal("http://cell-b", router.Table.Last!.FindByCode("aa")?.Address);
            Assert.Equal([old], await app.ExecuteAsync(Rows).ConfigureAwait(false));
            using var release = new NpgsqlCommand("rollback", holder);
            await release.ExecuteNonQueryAsync(CellApp.Token).ConfigureAwait(false);
        }

        var confirmed = "running " + (await app.ExecuteAsync(Revision).ConfigureAwait(false)).Single();
        await CellApp.WaitAsync(async () => (await app.ExecuteAsync(Rows).ConfigureAwait(false)).Single() == confirmed).ConfigureAwait(false);
    });

    [DatabaseFact]
    public Task StoppingRouterReportsItAndRemovesItsRowLast() => CellApp.RunInCellAsync(async app =>
    {
        var other = await StartAsync(app).ConfigureAwait(false);
        await using var otherLifetime = other.ConfigureAwait(false);
        var router = await StartAsync(app, ("ROUTER_STOP_DELAY_SECONDS", "4")).ConfigureAwait(false);
        await using var lifetime = router.ConfigureAwait(false);

        var stop = router.Web.StopAsync(CancellationToken.None);
        await CellApp.WaitAsync(async () => (await app.ExecuteAsync(Rows).ConfigureAwait(false))[^1].StartsWith("stopping", StringComparison.Ordinal)).ConfigureAwait(false);
        Assert.False(stop.IsCompleted);
        await stop.ConfigureAwait(false);

        Assert.StartsWith("running", (await app.ExecuteAsync(Rows).ConfigureAwait(false)).Single(), StringComparison.Ordinal);
    });

    [DatabaseFact]
    public Task RouterRemovesTheRowsOfLostRouters() => CellApp.RunInCellAsync(async app =>
    {
        await app.ExecuteAsync("""
            insert into framework.cell_instances (id, role, host, version, state, heartbeat_at)
            values (gen_random_uuid(), 'router', 'lost', '1.0.0', 'running', now() - interval '3 days')
            """).ConfigureAwait(false);
        var router = await RoutedCells.StartRouterAsync(app, null).ConfigureAwait(false);
        await using var lifetime = router.ConfigureAwait(false);

        await CellApp.WaitAsync(async () => (await app.ExecuteAsync("select host from framework.cell_instances").ConfigureAwait(false)) is [not "lost"]).ConfigureAwait(false);
    });

    [DatabaseFact]
    public Task RouterStartsWithoutTheCentralDatabaseAndWorksWhenItComes() => CellApp.RunInCellAsync(async app =>
    {
        var proxy = StallingProxy.For(app);
        await using var proxyLifetime = proxy.ConfigureAwait(false);
        proxy.Refuse(true);
        var router = await StartBehindAsync(app, proxy, null).ConfigureAwait(false);
        await using var lifetime = router.ConfigureAwait(false);
        Assert.Equal(503, (await router.GetAsync("aa.example.com", "/").ConfigureAwait(false)).Status);

        proxy.Refuse(false);
        await RoutedCells.WaitUntilReadyAsync(router).ConfigureAwait(false);

        // The address of the cell in this test does not exist, so this answer proves that the router used its routes.
        Assert.Equal(502, (await router.GetAsync("aa.example.com", "/").ConfigureAwait(false)).Status);
    });

    /// <summary>A name that does not resolve fails with another error than a server that refuses, and counts as a lost database too.</summary>
    [DatabaseFact]
    public Task HostNameThatDoesNotResolveIsALostDatabase() => CellApp.RunInCellAsync(async app =>
    {
        using var log = new CellLog("Larasharp.Framework.Tenancy.Router");
        var router = await RouterApp.StartWithAsync(
            builder => log.Register(builder.Services), RoutedCells.SettingsOf(app, ("DB_HOST", "database.invalid"))).ConfigureAwait(false);
        await using var lifetime = router.ConfigureAwait(false);

        await CellApp.WaitAsync(() => Task.FromResult(log.Entries.Count > 0)).ConfigureAwait(false);
        Assert.Contains("cannot read the routes", log.Entries.First(), StringComparison.Ordinal);
        Assert.Equal(503, (await router.GetAsync("aa.example.com", "/").ConfigureAwait(false)).Status);
        await router.Web.StopAsync(CancellationToken.None).ConfigureAwait(false);
    });

    [DatabaseFact]
    public Task LastRoutesWorkFor15SecondsWithoutTheCentralDatabase() => CellApp.RunInCellAsync(async app =>
    {
        var clock = new ManualTime();
        var proxy = StallingProxy.For(app);
        await using var proxyLifetime = proxy.ConfigureAwait(false);
        var router = await StartBehindAsync(app, proxy, clock).ConfigureAwait(false);
        await using var lifetime = router.ConfigureAwait(false);
        await RoutedCells.WaitUntilReadyAsync(router).ConfigureAwait(false);
        proxy.Refuse(true);
        await proxy.StallAsync().ConfigureAwait(false);

        clock.Advance(TimeSpan.FromSeconds(14.9));
        Assert.Equal(502, (await router.GetAsync("aa.example.com", "/").ConfigureAwait(false)).Status);
        Assert.Equal(200, (await router.GetAsync("127.0.0.1", "/health/ready").ConfigureAwait(false)).Status);
        clock.Advance(TimeSpan.FromSeconds(0.1));
        Assert.Equal(503, (await router.GetAsync("aa.example.com", "/").ConfigureAwait(false)).Status);
        Assert.Equal(503, (await router.GetAsync("127.0.0.1", "/health/ready").ConfigureAwait(false)).Status);

        proxy.Refuse(false);
        await CellApp.WaitAsync(() =>
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            return Task.FromResult(router.Table.IsReady);
        }).ConfigureAwait(false);
    });

    [DatabaseFact]
    public Task OnlyAnActiveCellOfTheNewestVersionServesRequestsWithoutATenant() => CellApp.RunInCellAsync(async app =>
    {
        await app.ExecuteAsync("""
            update framework.cells set version_line = '1.9' where name = 'cell-a';
            update framework.cells set version_line = '1.10' where name = 'cell-b';
            insert into framework.cells (id, name, version_line, version, api_url, database_login, status) values
                (gen_random_uuid(), 'cell-c', '99999999999.0', '99999999999.0.0', 'http://cell-c', 'cell-c', 'draining'),
                (gen_random_uuid(), 'cell-d', '3.0', null, null, null, 'creating')
            """).ConfigureAwait(false);
        var router = await RoutedCells.StartRouterAsync(app, null).ConfigureAwait(false);
        await using var lifetime = router.ConfigureAwait(false);
        await RoutedCells.WaitUntilReadyAsync(router).ConfigureAwait(false);
        Assert.Equal("http://cell-b", router.Table.Last!.DefaultAddress);

        await app.ChangeRoutingAsync("update framework.cells set status = 'draining' where status = 'active'").ConfigureAwait(false);
        await CellApp.WaitAsync(() => Task.FromResult(router.Table.Last!.DefaultAddress is null)).ConfigureAwait(false);
        Assert.Equal(503, (await router.GetAsync("admin.example.com", "/").ConfigureAwait(false)).Status);
        Assert.Equal("http://cell-a", router.Table.Last!.FindByCode("aa")?.Address);
    });

    /// <summary>One wrong address must neither stop the router nor take the requests of the other cells.</summary>
    [DatabaseFact]
    public Task CellWithAnUnusableAddressHarmsNoOtherCell() => CellApp.RunInCellAsync(async app =>
    {
        await app.ExecuteAsync("""
            insert into framework.cells (id, name, version_line, version, api_url, database_login, status)
            values (gen_random_uuid(), 'cell-z', '9.0', '9.0.0', 'ftp://cell-z', 'cell-z', 'active')
            """).ConfigureAwait(false);
        await app.AssignAsync("bb", "cell-z").ConfigureAwait(false);
        using var log = new CellLog("Larasharp.Framework.Tenancy.Router");
        var router = await RouterApp.StartWithAsync(builder => log.Register(builder.Services), RoutedCells.SettingsOf(app)).ConfigureAwait(false);
        await using var lifetime = router.ConfigureAwait(false);
        await RoutedCells.WaitUntilReadyAsync(router).ConfigureAwait(false);
        var first = router.Table.Last;
        await CellApp.WaitAsync(() => Task.FromResult(!ReferenceEquals(router.Table.Last, first))).ConfigureAwait(false);

        // Nothing listens at the addresses of the other cells in this test, so 502 proves that the router chose one of them.
        foreach (var host in (string[])["aa.example.com", "bb.example.com", "admin.example.com"])
            Assert.Equal((host, 502), (host, (await router.GetAsync(host, "/").ConfigureAwait(false)).Status));
        Assert.Contains("'ftp://cell-z'", Assert.Single(log.Entries), StringComparison.Ordinal);
    });

    /// <summary>The router reads every route each second, so one reading must take much less than that.</summary>
    [DatabaseFact]
    public Task TenThousandHostnamesFitIntoOneHeartbeat() => CellApp.RunInCellAsync(async app =>
    {
        await app.ChangeRoutingAsync("""
            insert into framework.tenants (id, code, name, time_zone, status, database_name, created_at, updated_at, cell_id)
            select gen_random_uuid(), 'many' || number, 'Many', 'UTC', 'active', 'many' || number, now(), now(), (select id from framework.cells where name = 'cell-b')
            from generate_series(1, 10000) as number;
            insert into framework.tenant_hostnames (hostname, tenant_id, created_at)
            select code || '.example.com', id, now() from framework.tenants where code like 'many%';
            insert into framework.tenant_keys (key, tenant_id, purpose, created_at)
            select 'tk_' || md5(code) || '00000000', id, 'webhook', now() from framework.tenants where code like 'many%'
            """).ConfigureAwait(false);
        var router = await RoutedCells.StartRouterAsync(app, new ManualTime()).ConfigureAwait(false);
        await using var lifetime = router.ConfigureAwait(false);
        await CellApp.WaitAsync(async () => (await app.ExecuteAsync(Rows).ConfigureAwait(false)).Length == 1).ConfigureAwait(false);
        var heart = router.Web.Services.GetRequiredService<RouterHeart>();
        List<double> times = [];
        var allocated = GC.GetTotalAllocatedBytes(precise: true);
        for (var number = 0; number < 20; number++)
        {
            var startedAt = Stopwatch.GetTimestamp();
            await heart.BeatAsync(CellApp.Token).ConfigureAwait(false);
            times.Add(Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
        }

        times.Sort();
        var megabytes = (GC.GetTotalAllocatedBytes(precise: true) - allocated) / 20 / 1e6;
        TestContext.Current.TestOutputHelper?.WriteLine(string.Create(
            CultureInfo.InvariantCulture, $"One heartbeat: median {times[10]:F0} ms, slowest {times[^1]:F0} ms, {megabytes:F1} MB allocated."));
        Assert.Equal("http://cell-b", router.Table.Last!.FindByHostname("many10000.example.com")?.Address);
        Assert.InRange(times[10], 0, 1000);
    });

    /// <summary>Starts a router, and waits until its row is there.</summary>
    private static async Task<RouterApp> StartAsync(CellApp app, params (string Name, string Value)[] settings)
    {
        var before = (await app.ExecuteAsync(Rows).ConfigureAwait(false)).Length;
        var router = await RoutedCells.StartRouterAsync(app, null, settings).ConfigureAwait(false);
        await CellApp.WaitAsync(async () => (await app.ExecuteAsync(Rows).ConfigureAwait(false)).Length > before).ConfigureAwait(false);
        return router;
    }

    private static Task<RouterApp> StartBehindAsync(CellApp app, StallingProxy proxy, TimeProvider? time) => RoutedCells.StartRouterAsync(
        app, time, ("DB_HOST", "127.0.0.1"), ("DB_PORT", proxy.Port.ToString(CultureInfo.InvariantCulture)));
}
