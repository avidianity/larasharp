using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Tests.Integration.Database;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy;

[Trait("Category", "Integration")]
public sealed class TenantCommandTests
{
    [Theory(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = TenancyDrivers.Skip)]
    [InlineData("pgsql")]
    [InlineData("sqlite")]
    public Task TenantMovesThroughItsStates(string driver) => TenancyDrivers.RunAsync(driver, async app =>
    {
        Assert.Contains("There are no tenants.", await app.RunAsync("tenant:list").ConfigureAwait(false), StringComparison.Ordinal);
        await app.RunAsync("tenant:create", "acme", "--name=Acme GmbH", "--hostname=MÜNCHEN.example.com:443", "--hostname=acme.example.com", "--time-zone=Europe/Berlin").ConfigureAwait(false);

        var list = await app.RunAsync("tenant:list").ConfigureAwait(false);
        Assert.Contains("acme.example.com, xn--mnchen-3ya.example.com", list, StringComparison.Ordinal);
        Assert.Contains("Europe/Berlin", list, StringComparison.Ordinal);
        await RefusesAsync(app, "Tenant 'acme' already exists.", "tenant:create", "acme").ConfigureAwait(false);
        Assert.Contains("already active", await app.RunAsync("tenant:resume", "acme").ConfigureAwait(false), StringComparison.Ordinal);
        await app.RunAsync("tenant:pause", "acme").ConfigureAwait(false);
        Assert.Contains("already paused", await app.RunAsync("tenant:pause", "acme").ConfigureAwait(false), StringComparison.Ordinal);
        await app.RunAsync("tenant:resume", "acme").ConfigureAwait(false);
        await app.RunAsync("tenant:close", "acme").ConfigureAwait(false);
        await RefusesAsync(app, "is closed, so it cannot become active", "tenant:resume", "acme").ConfigureAwait(false);
        await RefusesAsync(app, "is closed, so it cannot become paused", "tenant:pause", "acme").ConfigureAwait(false);
        await RefusesAsync(app, "There is no tenant 'other'.", "tenant:close", "other").ConfigureAwait(false);
        await app.UseAsync(services => TenancyWorkspace.InTenantAsync(services, "acme", async scoped =>
            Assert.Equal(0, await CountAsync(scoped).ConfigureAwait(false)))).ConfigureAwait(false);
    });

    [Theory(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = TenancyDrivers.Skip)]
    [InlineData("pgsql")]
    [InlineData("sqlite")]
    public Task HostnameBelongsToOneTenant(string driver) => TenancyDrivers.RunAsync(driver, async app =>
    {
        await app.CreateTenantsAsync("aa", "bb").ConfigureAwait(false);

        Assert.Contains("shop.example.com", await app.RunAsync("tenant:hostname", "aa", "--add=Shop.Example.com.").ConfigureAwait(false), StringComparison.Ordinal);
        await app.RunAsync("tenant:hostname", "aa", "--add=shop.example.com").ConfigureAwait(false);
        await RefusesAsync(app, "already belongs to tenant 'aa'", "tenant:hostname", "bb", "--add=shop.example.com").ConfigureAwait(false);
        await RefusesAsync(app, "already belongs to tenant 'aa'", "tenant:create", "cc", "--hostname=shop.example.com").ConfigureAwait(false);
        await RefusesAsync(app, "does not have the hostname", "tenant:hostname", "bb", "--remove=shop.example.com").ConfigureAwait(false);
        await RefusesAsync(app, "is a central host", "tenant:hostname", "bb", "--add=ADMIN.example.com").ConfigureAwait(false);
        await RefusesAsync(app, "is not a valid hostname", "tenant:hostname", "bb", "--add=a b").ConfigureAwait(false);
        await RefusesAsync(app, "A tenant code has", "tenant:create", "A").ConfigureAwait(false);
        await RefusesAsync(app, "is not a known time zone", "tenant:create", "dd", "--time-zone=Mars/Base").ConfigureAwait(false);
        var output = await app.RunAsync("tenant:hostname", "aa", "--remove=shop.example.com").ConfigureAwait(false);
        Assert.EndsWith("aa.example.com", output.TrimEnd(), StringComparison.Ordinal);
        Assert.DoesNotContain("cc", await app.RunAsync("tenant:list").ConfigureAwait(false), StringComparison.Ordinal);
    });

    [Theory(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = TenancyDrivers.Skip)]
    [InlineData("pgsql")]
    [InlineData("sqlite")]
    public Task CreationContinuesAfterAStopAtEveryStep(string driver) => TenancyDrivers.RunAsync(driver, async app =>
    {
        const int Steps = 5;
        for (var stop = 1; stop <= Steps; stop++)
        {
            var code = $"stop{stop}";
            string[] command = ["tenant:create", code, $"--hostname={code}.example.com", "--seed"];
            var writer = new StoppingWriter(stop);
            await using (writer.ConfigureAwait(false))
                Assert.Equal(1, await app.RunAsync(writer, command).ConfigureAwait(false));
            await app.UseAsync(async services => Assert.Equal(
                TenantStatus.Provisioning,
                (await services.GetRequiredService<ITenantStore>().FindByCodeAsync(code, TenancyWorkspace.Token).ConfigureAwait(false))!.Status)).ConfigureAwait(false);

            Assert.Contains($"Tenant '{code}' is active.", await app.RunAsync(command).ConfigureAwait(false), StringComparison.Ordinal);
            await app.UseAsync(services => TenancyWorkspace.InTenantAsync(services, code, async scoped =>
                Assert.Equal(1, await CountAsync(scoped).ConfigureAwait(false)))).ConfigureAwait(false);
        }
    });

    [Theory(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = TenancyDrivers.Skip)]
    [InlineData("pgsql")]
    [InlineData("sqlite")]
    public Task TwoRunsAtTheSameTimeCreateOneTenant(string driver) => TenancyDrivers.RunAsync(driver, async app =>
    {
        var runs = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
            app.TryRunAsync("tenant:create", "acme", "--seed", "--hostname=acme.example.com")))).ConfigureAwait(false);

        Assert.Single(runs, run => run.ExitCode == 0);
        Assert.All(runs.Where(run => run.ExitCode != 0), run => Assert.Contains("already exists", run.Output, StringComparison.Ordinal));
        await app.UseAsync(services => TenancyWorkspace.InTenantAsync(services, "acme", async scoped =>
            Assert.Equal(1, await CountAsync(scoped).ConfigureAwait(false)))).ConfigureAwait(false);
    });

    [Theory(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = TenancyDrivers.Skip)]
    [InlineData("pgsql")]
    [InlineData("sqlite")]
    public Task MigrationsStopAtTheFirstTenantThatFails(string driver) => TenancyDrivers.RunAsync(driver, async app =>
    {
        await app.CreateTenantsAsync("aa", "bb", "cc", "dd").ConfigureAwait(false);
        await app.RunAsync("tenant:close", "aa").ConfigureAwait(false);
        await app.RunAsync("tenant:pause", "bb").ConfigureAwait(false);
        await app.UseAsync(services => TenancyWorkspace.InTenantAsync(services, "cc", scoped =>
            scoped.GetRequiredService<IDatabaseConnection>().ExecuteAsync(SqlQuery.Raw("create table orders (id text)"), TenancyWorkspace.Token))).ConfigureAwait(false);
        app.AddMigration("20260301000000_orders", "create table orders (id text primary key);", "drop table orders;");

        var (exitCode, output) = await app.TryRunAsync("tenant:migrate").ConfigureAwait(false);

        Assert.Equal(1, exitCode);
        Assert.Contains("Tenant 'cc' failed: Migration '20260301000000_orders.sql' failed", output, StringComparison.Ordinal);
        Assert.Contains("Done: bb", output, StringComparison.Ordinal);
        Assert.Contains("Failed: cc", output, StringComparison.Ordinal);
        Assert.Contains("Not started: dd", output, StringComparison.Ordinal);
        Assert.DoesNotContain("aa", output, StringComparison.Ordinal);
        await app.UseAsync(services => TenancyWorkspace.InTenantAsync(services, "cc", scoped =>
            scoped.GetRequiredService<IDatabaseConnection>().ExecuteAsync(SqlQuery.Raw("drop table orders"), TenancyWorkspace.Token))).ConfigureAwait(false);
        Assert.Contains("Done: bb, cc, dd", await app.RunAsync("tenant:migrate").ConfigureAwait(false), StringComparison.Ordinal);
    });

    [Theory(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = TenancyDrivers.Skip)]
    [InlineData("pgsql")]
    [InlineData("sqlite")]
    public Task DatabaseCommandsAcceptOneTenant(string driver) => TenancyDrivers.RunAsync(driver, async app =>
    {
        await app.CreateTenantsAsync("aa", "bb").ConfigureAwait(false);
        await app.RunAsync("tenant:db:seed", "--tenant=aa", "--class=DatabaseSeeder").ConfigureAwait(false);
        await app.UseAsync(async services =>
        {
            await TenancyWorkspace.InTenantAsync(services, "aa", async scoped => Assert.Equal(1, await CountAsync(scoped).ConfigureAwait(false))).ConfigureAwait(false);
            await TenancyWorkspace.InTenantAsync(services, "bb", async scoped => Assert.Equal(0, await CountAsync(scoped).ConfigureAwait(false))).ConfigureAwait(false);
        }).ConfigureAwait(false);

        Assert.Contains("[pretend rollback] 20260201000000_items.sql", await app.RunAsync("tenant:migrate:rollback", "--tenant=bb", "--pretend").ConfigureAwait(false), StringComparison.Ordinal);
        await app.RunAsync("tenant:migrate:rollback", "--tenant=bb", "--step=1").ConfigureAwait(false);
        Assert.Contains("ending", await app.RunAsync("tenant:migrate:status", "--tenant=bb").ConfigureAwait(false), StringComparison.Ordinal);
        Assert.DoesNotContain("ending", await app.RunAsync("tenant:migrate:status", "--tenant=aa").ConfigureAwait(false), StringComparison.Ordinal);
        Assert.DoesNotContain("items", await app.RunAsync("migrate:status").ConfigureAwait(false), StringComparison.Ordinal);
        await app.RunAsync("tenant:close", "aa").ConfigureAwait(false);
        await RefusesAsync(app, "Tenant 'aa' is closed.", "tenant:migrate", "--tenant=aa").ConfigureAwait(false);
        await RefusesAsync(app, "There is no tenant 'zz'.", "tenant:migrate", "--tenant=zz").ConfigureAwait(false);
        await RefusesAsync(app, "Seeder 'Nope' is not registered.", "tenant:db:seed", "--tenant=bb", "--class=Nope").ConfigureAwait(false);
    });

    [Theory(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = TenancyDrivers.Skip)]
    [InlineData("pgsql")]
    [InlineData("sqlite")]
    public Task CreationRefusesADatabaseOfSomeoneElse(string driver) => TenancyDrivers.RunAsync(driver, async app =>
    {
        await app.CreateTenantsAsync("a-b").ConfigureAwait(false);
        var table = driver == "pgsql" ? "framework.tenants" : "tenants";
        await app.UseAsync(services => services.GetRequiredService<IDatabaseManager>().Connection().ExecuteAsync(SqlQuery.Raw($"delete from {table}"), TenancyWorkspace.Token)).ConfigureAwait(false);

        await RefusesAsync(app, $"Database '{app.DatabaseName("a-b")}' already exists and does not belong to tenant", "tenant:create", "a-b").ConfigureAwait(false);
    });

    [Theory(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = TenancyDrivers.Skip)]
    [InlineData("pgsql")]
    [InlineData("sqlite")]
    public Task RunExecutesAnotherCommandInsideTheTenant(string driver) => TenancyDrivers.RunAsync(driver, async app =>
    {
        await app.CreateTenantsAsync("aa", "bb").ConfigureAwait(false);

        await app.RunAsync("tenant:run", "aa", "--", "items:add", "--name=first").ConfigureAwait(false);

        Assert.Contains("aa: first", await app.RunAsync("tenant:run", "aa", "items:list").ConfigureAwait(false), StringComparison.Ordinal);
        Assert.Contains("bb: none", await app.RunAsync("tenant:run", "bb", "items:list").ConfigureAwait(false), StringComparison.Ordinal);
        Assert.NotEqual(0, (await app.TryRunAsync("items:list").ConfigureAwait(false)).ExitCode);
        Assert.NotEqual(0, (await app.TryRunAsync("tenant:run", "aa", "items:nope").ConfigureAwait(false)).ExitCode);
        await RefusesAsync(app, "'migrate' works on the central application", "tenant:run", "aa", "migrate").ConfigureAwait(false);
        await app.RunAsync("tenant:close", "aa").ConfigureAwait(false);
        await RefusesAsync(app, "Tenant 'aa' is closed.", "tenant:run", "aa", "items:list").ConfigureAwait(false);
    }, modules: new ItemCommands());

    private static async Task RefusesAsync(TenancyWorkspace app, string reason, params string[] arguments)
    {
        var (exitCode, output) = await app.TryRunAsync(arguments).ConfigureAwait(false);
        Assert.Equal(1, exitCode);
        Assert.Contains(reason, output, StringComparison.Ordinal);
    }

    private static Task<long> CountAsync(IServiceProvider services) =>
        services.GetRequiredService<IDatabaseConnection>().ScalarAsync<long>(SqlQuery.Raw("select count(*) from items"), TenancyWorkspace.Token);
}
