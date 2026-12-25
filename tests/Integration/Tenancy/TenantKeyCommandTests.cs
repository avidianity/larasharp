using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Databases;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy;

/// <summary>Creates, replaces and removes the public keys of tenants on both databases.</summary>
[Trait("Category", "Integration")]
public sealed class TenantKeyCommandTests
{
    [DatabaseTheory, EveryDatabase]
    public Task TenantHasOneCurrentKeyOfEachPurpose(string driver) => TenancyDrivers.RunAsync(driver, async app =>
    {
        await app.CreateTenantsAsync("aa", "bb").ConfigureAwait(true);
        Assert.Contains("Tenant 'aa' has no keys.", await app.RunAsync("tenant:key", "aa").ConfigureAwait(true), StringComparison.Ordinal);

        var webhook = await TenantKeyOutput.CreateAsync(app, "aa", "webhook").ConfigureAwait(true);
        var output = await app.RunAsync("tenant:key", "aa", "--create=websocket").ConfigureAwait(true);
        Assert.Contains("TENANCY_SHARED_HOSTS is empty", output, StringComparison.Ordinal);
        var websocket = Assert.Single(TenantKeyOutput.Read(output), key => key != webhook);
        await TenantKeyOutput.CreateAsync(app, "bb", "webhook").ConfigureAwait(true);

        await RefusesAsync(app, "Tenant 'aa' already has a webhook key. Use --replace=webhook", "aa", "--create=webhook").ConfigureAwait(true);
        Assert.Equal("aa", await FindAsync(app, webhook, TenantKeyPurpose.Webhook).ConfigureAwait(true));
        Assert.Equal("aa", await FindAsync(app, websocket, TenantKeyPurpose.WebSocket).ConfigureAwait(true));
        Assert.Null(await FindAsync(app, webhook, TenantKeyPurpose.WebSocket).ConfigureAwait(true));
        Assert.Null(await FindAsync(app, websocket, TenantKeyPurpose.Webhook).ConfigureAwait(true));
    });

    [DatabaseTheory, EveryDatabase]
    public Task ReplacedKeyWorksUntilItsTimeHasPassed(string driver)
    {
        var time = new ManualTimeModule();
        return TenancyDrivers.RunAsync(driver, async app =>
        {
            await app.CreateTenantsAsync("aa").ConfigureAwait(true);
            var first = await TenantKeyOutput.CreateAsync(app, "aa", "webhook").ConfigureAwait(true);

            var output = await app.RunAsync("tenant:key", "aa", "--replace=webhook").ConfigureAwait(true);

            Assert.Contains("2026-01-08 00:00 UTC", output, StringComparison.Ordinal);
            var keys = TenantKeyOutput.Read(output);
            Assert.Equal(2, keys.Length);
            Assert.Equal(first, keys[1]);
            time.Clock.Advance(TimeSpan.FromDays(7) - TimeSpan.FromSeconds(1));
            foreach (var key in keys)
                Assert.Equal("aa", await FindAsync(app, key, TenantKeyPurpose.Webhook).ConfigureAwait(true));

            time.Clock.Advance(TimeSpan.FromSeconds(1));
            Assert.Null(await FindAsync(app, first, TenantKeyPurpose.Webhook).ConfigureAwait(true));
            Assert.Equal([keys[0]], TenantKeyOutput.Read(await app.RunAsync("tenant:key", "aa").ConfigureAwait(true)));

            output = await app.RunAsync("tenant:key", "aa", "--replace=webhook", "--keep-days=0").ConfigureAwait(true);
            Assert.NotEqual(keys[0], Assert.Single(TenantKeyOutput.Read(output)));
            Assert.Null(await FindAsync(app, keys[0], TenantKeyPurpose.Webhook).ConfigureAwait(true));
        }, modules: time);
    }

    [DatabaseTheory, EveryDatabase]
    public Task EveryReplacementAtTheSameTimeGivesANewKey(string driver) => TenancyDrivers.RunAsync(driver, async app =>
    {
        await app.CreateTenantsAsync("aa").ConfigureAwait(true);
        await TenantKeyOutput.CreateAsync(app, "aa", "webhook").ConfigureAwait(true);

        for (var round = 1; round <= 10; round++)
        {
            await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => app.RunAsync("tenant:key", "aa", "--replace=webhook"))).ConfigureAwait(true);
            var output = await app.RunAsync("tenant:key", "aa").ConfigureAwait(true);
            Assert.Equal(1 + (4 * round), TenantKeyOutput.Read(output).Length);
            Assert.Single(output.Split('\n'), static line => line.Contains("no limit", StringComparison.Ordinal));
        }
    });

    /// <summary>Holds the row of the tenant until every replacement waits, so all of them meet.</summary>
    [DatabaseTheory, InlineData("pgsql")]
    public Task ReplacementsThatWaitForEachOtherAllGiveANewKey(string driver) => TenancyDrivers.RunAsync(driver, async app =>
    {
        await app.CreateTenantsAsync("aa").ConfigureAwait(true);
        await TenantKeyOutput.CreateAsync(app, "aa", "webhook").ConfigureAwait(true);
        Task<string>[] replacements = [];

        await app.UseAsync(async services =>
        {
            var central = services.GetRequiredService<IDatabaseManager>().CentralConnection();
            await central.TransactionAsync(async _ =>
            {
                await central.ScalarAsync<int>(SqlQuery.Raw("select 1 from framework.tenants where code = 'aa' for update"), TenancyWorkspace.Token).ConfigureAwait(false);
                replacements = [.. Enumerable.Range(0, 4).Select(_ => app.RunAsync("tenant:key", "aa", "--replace=webhook"))];
                await WaitForLocksAsync(central, replacements.Length).ConfigureAwait(false);
            }, cancellationToken: TenancyWorkspace.Token).ConfigureAwait(false);
        }).ConfigureAwait(true);

        await Task.WhenAll(replacements).ConfigureAwait(true);
        Assert.Equal(5, TenantKeyOutput.Read(await app.RunAsync("tenant:key", "aa").ConfigureAwait(true)).Length);
    });

    [DatabaseTheory, EveryDatabase]
    public Task CommandWithTwoActionsChangesNothing(string driver) => TenancyDrivers.RunAsync(driver, async app =>
    {
        await app.CreateTenantsAsync("aa").ConfigureAwait(true);
        var key = await TenantKeyOutput.CreateAsync(app, "aa", "webhook").ConfigureAwait(true);

        foreach (var arguments in (string[][])
            [["--create=websocket", "--replace=webhook"], ["--create=websocket", "--remove=" + key], ["--replace=webhook", "--remove=" + key]])
            await RefusesAsync(app, "Use only one of --create, --replace and --remove.", ["aa", .. arguments]).ConfigureAwait(true);

        Assert.Equal([key], TenantKeyOutput.Read(await app.RunAsync("tenant:key", "aa").ConfigureAwait(true)));
    });

    /// <summary>A tenant can own a hostname before it becomes a shared host.</summary>
    [DatabaseTheory, EveryDatabase]
    public Task KeyFindsATenantWithItsNextHostnameWhenTheFirstIsShared(string driver) => TenancyDrivers.RunAsync(driver, async app =>
    {
        await app.CreateTenantsAsync("aa").ConfigureAwait(true);
        await app.RunAsync("tenant:hostname", "aa", "--add=next.example.com").ConfigureAwait(true);
        var key = await TenantKeyOutput.CreateAsync(app, "aa", "webhook").ConfigureAwait(true);

        await app.UseAsync(async services =>
        {
            var options = new TenancyOptions { SharedHosts = ["aa.example.com"] }.Validated();
            var store = new TenantStore(services.GetRequiredService<IDatabaseManager>(), TimeProvider.System, options);
            var tenant = await store.FindByKeyAsync(key, TenantKeyPurpose.Webhook, TenancyWorkspace.Token).ConfigureAwait(true);
            Assert.Equal(("aa", "next.example.com"), (tenant?.Code, tenant?.Hostname));
        }).ConfigureAwait(true);
    });

    [DatabaseTheory, EveryDatabase]
    public Task OnlyTheOwnerOfAKeyCanLoseIt(string driver) => TenancyDrivers.RunAsync(driver, async app =>
    {
        await app.CreateTenantsAsync("aa", "bb").ConfigureAwait(true);
        var key = await TenantKeyOutput.CreateAsync(app, "aa", "websocket").ConfigureAwait(true);

        await RefusesAsync(app, $"Tenant 'bb' does not have the key '{key}'.", "bb", "--remove=" + key).ConfigureAwait(true);
        Assert.Equal("aa", await FindAsync(app, key, TenantKeyPurpose.WebSocket).ConfigureAwait(true));
        Assert.Contains("has no keys", await app.RunAsync("tenant:key", "aa", "--remove=" + key).ConfigureAwait(true), StringComparison.Ordinal);
        Assert.Null(await FindAsync(app, key, TenantKeyPurpose.WebSocket).ConfigureAwait(true));

        await RefusesAsync(app, "Tenant 'aa' has no current websocket key. Use --create=websocket.", "aa", "--replace=websocket").ConfigureAwait(true);
        await RefusesAsync(app, "'email' is not a purpose of a key.", "aa", "--create=email").ConfigureAwait(true);
        await RefusesAsync(app, "--keep-days must be a whole number from 0 to 3650.", "aa", "--replace=webhook", "--keep-days=-1").ConfigureAwait(true);
        await RefusesAsync(app, "--keep-days works only with --replace.", "aa", "--create=webhook", "--keep-days=1").ConfigureAwait(true);
        await RefusesAsync(app, "There is no tenant 'zz'.", "zz").ConfigureAwait(true);
    });

    private static async Task RefusesAsync(TenancyWorkspace app, string reason, params string[] arguments)
    {
        var (exitCode, output) = await app.TryRunAsync(["tenant:key", .. arguments]).ConfigureAwait(false);
        Assert.Equal(1, exitCode);
        Assert.Contains(reason, output, StringComparison.Ordinal);
    }

    private static async Task WaitForLocksAsync(IDatabaseConnection central, int count)
    {
        var waiting = SqlQuery.Raw("select count(*) from pg_stat_activity where datname = current_database() and wait_event_type = 'Lock'");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TenancyWorkspace.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        while (await central.ScalarAsync<long>(waiting, limit.Token).ConfigureAwait(false) < count)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), limit.Token).ConfigureAwait(false);
            // PostgreSQL shows the same activity until the transaction ends or clears it.
            await central.ExecuteAsync(SqlQuery.Raw("select pg_stat_clear_snapshot()"), limit.Token).ConfigureAwait(false);
        }
    }

    private static async Task<string?> FindAsync(TenancyWorkspace app, string key, TenantKeyPurpose purpose)
    {
        string? code = null;
        await app.UseAsync(async services =>
            code = (await services.GetRequiredService<TenantStore>().FindByKeyAsync(key, purpose, TenancyWorkspace.Token).ConfigureAwait(false))?.Code).ConfigureAwait(false);
        return code;
    }
}
