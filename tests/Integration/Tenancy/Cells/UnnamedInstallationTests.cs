using Larasharp.Framework.Authentication;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Scheduling.Contracts;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Tests.Support.Tenancy;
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
    public Task PostgresApplicationNeedsNoTablesOfTheCells() => TenancyDrivers.RunAsync("pgsql", async app =>
    {
        await app.CreateTenantsAsync("aa").ConfigureAwait(false);

        await AssertUnchangedAsync(app).ConfigureAwait(false);
    }, modules: new CellsTenancyServiceProvider());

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
