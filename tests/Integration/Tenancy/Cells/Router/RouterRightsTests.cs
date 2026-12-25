using Larasharp.Tests.Support.Http;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Router;

/// <summary>Runs routers whose login has only some rights in the central database.</summary>
[Trait("Category", "Integration")]
public sealed class RouterRightsTests
{
    private const string Rows = "select state from framework.cell_instances where role = 'router'";

    [DatabaseFact]
    public Task RouterNeedsOnlyTheRightsInTheGuide() => RunAsync(static async (app, login) =>
    {
        var router = await StartAsync(app, login, time: null).ConfigureAwait(false);
        await using (router.ConfigureAwait(false))
        {
            await RoutedCells.WaitUntilReadyAsync(router).ConfigureAwait(false);
            Assert.Equal(["running"], await app.ExecuteAsync(Rows).ConfigureAwait(false));
            await router.Web.StopAsync(CancellationToken.None).ConfigureAwait(false);
            Assert.Empty(await app.ExecuteAsync(Rows).ConfigureAwait(false));
        }

        // Everything else in these tables, such as the names of databases, is not for a router.
        Assert.Equal(
            [
                "cell_routing.id", "cell_routing.revision",
                "cells.api_url", "cells.id", "cells.name", "cells.status", "cells.version_line",
                "tenant_hostnames.hostname", "tenant_hostnames.tenant_id",
                "tenant_keys.expires_at", "tenant_keys.key", "tenant_keys.tenant_id",
                "tenants.cell_id", "tenants.code", "tenants.id", "tenants.status",
            ],
            await app.ExecuteAsync(
                $"""
                select tables.relname || '.' || columns.attname
                from pg_class as tables
                inner join pg_attribute as columns on tables.oid = columns.attrelid
                where tables.relnamespace = 'framework'::regnamespace and tables.relkind = 'r' and tables.relname <> 'cell_instances'
                    and columns.attnum > 0 and not columns.attisdropped
                    and has_column_privilege('{login.Name}', columns.attrelid, columns.attnum, 'select')
                order by (tables.relname || '.' || columns.attname) collate "C"
                """).ConfigureAwait(false));
    });

    /// <summary>Control counts a router without fresh reports as one that sends no requests, so fresh routes alone are not enough.</summary>
    [DatabaseFact]
    public Task RouterThatCannotReportStopsAfter15Seconds() => RunAsync(static async (app, login) =>
    {
        var clock = new ManualTime();
        var router = await StartAsync(app, login, clock).ConfigureAwait(false);
        await using var lifetime = router.ConfigureAwait(false);
        await RoutedCells.WaitUntilReadyAsync(router).ConfigureAwait(false);

        await app.ExecuteAsync($"revoke insert, update on framework.cell_instances from {login.Name}").ConfigureAwait(false);
        await AdvanceAsync(router, clock, TimeSpan.FromSeconds(13)).ConfigureAwait(false);
        Assert.Equal(502, (await router.GetAsync("aa.example.com", "/").ConfigureAwait(false)).Status);
        await AdvanceAsync(router, clock, TimeSpan.FromSeconds(4)).ConfigureAwait(false);
        Assert.Equal(503, (await router.GetAsync("aa.example.com", "/").ConfigureAwait(false)).Status);
        Assert.Equal(503, (await router.GetAsync("127.0.0.1", "/health/ready").ConfigureAwait(false)).Status);

        await app.ExecuteAsync($"grant insert, update on framework.cell_instances to {login.Name}").ConfigureAwait(false);
        await CellApp.WaitAsync(() =>
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            return Task.FromResult(router.Table.IsReady);
        }).ConfigureAwait(false);
    });

    /// <summary>Moves the clock by about this time, and proves that the router still reads its routes.</summary>
    private static async Task AdvanceAsync(RouterApp router, ManualTime clock, TimeSpan time)
    {
        clock.Advance(time - TimeSpan.FromSeconds(1));
        var before = router.Table.Last;
        await CellApp.WaitAsync(() =>
        {
            // The loop waits only after its last query, so one large step could come too early.
            clock.Advance(TimeSpan.FromMilliseconds(100));
            return Task.FromResult(!ReferenceEquals(router.Table.Last, before));
        }).ConfigureAwait(false);
    }

    private static Task RunAsync(Func<CellApp, CellLogin, Task> test) => CellApp.RunInCellAsync(async app =>
    {
        var login = await CellLogin.CreateAsync(app).ConfigureAwait(false);
        await using var lifetime = login.ConfigureAwait(false);
        await app.ExecuteAsync(ReadGrants().Replace("to router;", $"to {login.Name};", StringComparison.Ordinal)).ConfigureAwait(false);
        await test(app, login).ConfigureAwait(false);
    });

    private static Task<RouterApp> StartAsync(CellApp app, CellLogin login, TimeProvider? time) =>
        RoutedCells.StartRouterAsync(app, time, ("DB_USERNAME", login.Name), ("DB_PASSWORD", login.Password));

    /// <summary>Reads the rights from the guide, so an operator who follows it gets a working router.</summary>
    private static string ReadGrants()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "Larasharp.slnx")))
            folder = folder.Parent ?? throw new DirectoryNotFoundException("The tests must run inside the repository.");
        var guide = File.ReadAllText(Path.Combine(folder.FullName, "docs", "cells-router.md"));
        var start = guide.IndexOf("grant usage on schema framework", StringComparison.Ordinal);
        return guide[start..guide.IndexOf("```", start, StringComparison.Ordinal)];
    }
}
