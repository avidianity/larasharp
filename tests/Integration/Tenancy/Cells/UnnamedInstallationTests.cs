using Larasharp.Framework.Authentication;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Scheduling.Contracts;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Tests.Support.Tenancy;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells;

/// <summary>An application that has the package but no name works like one without the package.</summary>
[Trait("Category", "Integration")]
public sealed class UnnamedInstallationTests
{
    [Fact]
    public Task SqliteApplicationWorksAsBefore() => TenancyDrivers.RunAsync("sqlite", async app =>
    {
        await app.CreateTenantsAsync("aa").ConfigureAwait(false);

        await AssertUnchangedAsync(app).ConfigureAwait(false);
    }, modules: new CellsTenancyServiceProvider());

    [DatabaseFact]
    public Task PostgresApplicationWritesNothingToTheTablesOfTheCells() => CellApp.RunAsync(async app =>
    {
        app.Set("APP_MULTI_SERVER", "false");
        await app.Workspace.CreateTenantsAsync("aa").ConfigureAwait(false);

        await AssertUnchangedAsync(app.Workspace, async () =>
            Assert.Empty(await app.ExecuteAsync("select id from framework.cell_instances").ConfigureAwait(false))).ConfigureAwait(false);
    });

    /// <summary>The package has no tables here, and an application that never runs its install command must still start.</summary>
    [DatabaseFact]
    public Task PostgresApplicationNeedsNoTablesOfTheCells() => TenancyDrivers.RunInstalledAsync("pgsql", async app =>
    {
        await app.CreateTenantsAsync("aa").ConfigureAwait(false);

        await AssertUnchangedAsync(app).ConfigureAwait(false);
    }, modules: new CellsTenancyServiceProvider());

    /// <summary>The start refuses a process without a name, but this one already runs when the first cell appears.</summary>
    [DatabaseFact]
    public async Task RunningProcessStopsSoonAfterTheFirstCellAppears()
    {
        using var log = new CellLog();
        await CellApp.RunAsync(async app =>
        {
            await app.Workspace.CreateTenantsAsync("aa").ConfigureAwait(false);
            await app.AddCellAsync("cell-old", "retired").ConfigureAwait(false);
            var time = new ManualTimeModule();
            var web = await TenancyWebApp.StartAsync(app.Workspace, modules: [time, log]).ConfigureAwait(false);
            await using var lifetime = web.ConfigureAwait(false);
            var stopping = web.Web.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
            await WaitForCheckAsync().ConfigureAwait(false);
            Assert.False(stopping.IsCancellationRequested);
            Assert.Equal("aa:aa", await web.GetAsync("aa.example.com", "/tenant").ConfigureAwait(false));

            await app.AddCellAsync("cell-a").ConfigureAwait(false);
            await CellApp.WaitAsync(() =>
            {
                time.Clock.Advance(TimeSpan.FromSeconds(5));
                return Task.FromResult(stopping.IsCancellationRequested);
            }).ConfigureAwait(false);

            // The server remembers the last query of each connection.
            async Task WaitForCheckAsync()
            {
                var since = (await app.ExecuteAsync("select clock_timestamp()::text").ConfigureAwait(false)).Single();
                await CellApp.WaitAsync(async () =>
                {
                    time.Clock.Advance(TimeSpan.FromSeconds(5));
                    return (await app.ExecuteAsync(
                        $"select 1 from pg_stat_activity where datname = current_database() and query like '%framework.cells%retired%' and state = 'idle' and query_start > '{since}' and pid <> pg_backend_pid()").ConfigureAwait(false)).Length > 0;
                }).ConfigureAwait(false);
            }
        }).ConfigureAwait(false);

        Assert.Equal(
            ["Critical This process stops. The central database has cells. Set APP_INSTANCE to the name of the cell that this installation runs."],
            log.Entries);
    }

    /// <summary>A worker of the old installation would take the jobs of every cell.</summary>
    [DatabaseFact]
    public Task RunningWorkerEndsWhenTheFirstCellAppears() => CellApp.RunAsync(async app =>
    {
        var worker = app.Workspace.TryRunAsync("queue:work");
        await CellApp.WaitAsync(async () =>
        {
            Assert.False(worker.IsCompleted, worker.IsCompletedSuccessfully ? (await worker.ConfigureAwait(false)).Output : "The worker ended.");
            return (await app.ExecuteAsync(
                "select 1 from pg_stat_activity where datname = current_database() and query like '%job_atomics%' and pid <> pg_backend_pid()").ConfigureAwait(false)).Length > 0;
        }).ConfigureAwait(false);

        await app.AddCellAsync("cell-a").ConfigureAwait(false);

        await worker.WaitAsync(TimeSpan.FromSeconds(30), CellApp.Token).ConfigureAwait(false);
    });

    /// <summary>A busy machine needs longer for a connection than a heartbeat may wait, and this process has no heartbeat.</summary>
    [DatabaseFact]
    public Task SlowConnectionDoesNotStopTheStart() => CellApp.RunAsync(async app =>
    {
        app.UseRedisCache();
        var proxy = StallingProxy.For(app);
        await using var lifetime = proxy.ConfigureAwait(false);
        proxy.DelayNext(TimeSpan.FromSeconds(4));

        await app.Workspace.RunAsync("queue:work", "--stop-when-empty").ConfigureAwait(false);
    });

    private static async Task AssertUnchangedAsync(TenancyWorkspace app, Func<Task>? whileItRuns = null)
    {
        var web = await TenancyWebApp.StartAsync(app).ConfigureAwait(false);
        await using var lifetime = web.ConfigureAwait(false);
        Assert.Equal("aa:aa", await web.GetAsync("aa.example.com", "/tenant").ConfigureAwait(false));
        var services = web.Web.Services;
        Assert.IsNotType<CellGate>(services.GetRequiredService<ITenantGate>());
        Assert.Null(services.GetService<IMissedTasks>());
        await TenancyWorkspace.InTenantAsync(services, "aa", static tenant =>
        {
            Assert.IsType<CacheTokenRevocationStore>(tenant.GetRequiredService<ITokenRevocationStore>());
            return Task.CompletedTask;
        }).ConfigureAwait(false);
        if (whileItRuns is not null)
            await whileItRuns().ConfigureAwait(false);
    }
}
