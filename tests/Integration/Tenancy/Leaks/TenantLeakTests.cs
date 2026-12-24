using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Leaks;

/// <summary>Checks that the leak helper passes correct code and names what leaked in wrong code.</summary>
[Trait("Category", "Integration")]
public sealed class TenantLeakTests
{
    [DatabaseTheory, EveryDatabase]
    public Task CorrectCodePasses(string driver) => RunAsync(driver, async client =>
    {
        await TenantLeak.AssertNoneAsync(client, "aa", "bb", PostTo("/correct")).ConfigureAwait(false);
        await TenantLeak.AssertNoneAsync(client, "bb", "aa", static tenant => tenant.PostJsonAsync("/correct/same")).ConfigureAwait(false);
    });

    [DatabaseTheory, EveryDatabase]
    public Task DatabaseLeaksNameTheTableAndBothTenants(string driver) => RunAsync(driver, async client =>
    {
        Assert.Equal(
            "database table 'items' of tenant 'aa' changed while only tenant 'bb' worked",
            await FindLeakAsync(client, "aa", "bb", static (own, _) => own.PostJsonAsync("/fixed-tenant/same")).ConfigureAwait(false));
        Assert.Equal(
            "database table 'items' of tenant 'aa' changed while only tenant 'bb' worked",
            await FindLeakAsync(client, "bb", "aa", static (own, _) => own.PostJsonAsync("/fixed-tenant/same")).ConfigureAwait(false));
        Assert.Equal(
            "database table 'items' of tenant 'bb' contains the marker of tenant 'aa'",
            await FindLeakAsync(client, "aa", "bb", PostTo("/copy")).ConfigureAwait(false));
    });

    [DatabaseTheory]
    [InlineData("sqlite", "/memory", "response 'POST /memory/*' of tenant 'bb' contains the marker of tenant 'aa'")]
    [InlineData("sqlite", "/raw-cache", "cache key 'latest' has no tenant: tenant 'aa' wrote it and tenant 'bb' wrote it")]
    [InlineData("sqlite", "/raw-disk", "file 'latest.txt' has no tenant: tenant 'aa' wrote it and tenant 'bb' wrote it")]
    [InlineData("sqlite", "/central-messages", "broadcast channel 'orders.1': tenant 'aa' used it without a tenant, so it is not separate from tenant 'bb'")]
    [InlineData("sqlite", "/central-messages", "job 'Larasharp.Tests.Support.Tenancy.AddItemJob': tenant 'bb' used it without a tenant, so it is not separate from tenant 'aa'")]
    public Task OtherLeaksNameTheStoreTheKeyAndBothTenants(string driver, string path, string expected) => RunAsync(driver, async client =>
        Assert.Contains(expected, await FindLeakAsync(client, "aa", "bb", PostTo(path)).ConfigureAwait(false), StringComparison.Ordinal));

    [DatabaseTheory]
    [InlineData("sqlite")]
    public Task CheckRefusesATestThatProvesNothing(string driver) => RunAsync(driver, async client =>
    {
        await TenantLeak.AssertNoneAsync(client, "aa", "bb", PostTo("/raw-cache"), allowed: ["latest"]).ConfigureAwait(false);
        await Assert.ThrowsAsync<ArgumentException>(() => TenantLeak.AssertNoneAsync(client, "aa", "aa", PostTo("/correct"))).ConfigureAwait(false);
        var refused = await Assert.ThrowsAsync<TestAssertionException>(
            () => TenantLeak.AssertNoneAsync(client, "aa", "bb", static tenant => tenant.PostJsonAsync("/refused"))).ConfigureAwait(false);
        Assert.Equal("No request of tenant 'aa' succeeded, so the test proves nothing. POST /refused answered 404.", refused.Message);
    });

    [DatabaseTheory]
    [InlineData("sqlite")]
    public Task CheckRefusesAnActionThatNeverWorksInItsTenant(string driver) => RunAsync(driver, async client =>
    {
        const string end = ", and tenant 'aa' used no cache, disk, queue or broadcast, so the test proves nothing. Send the requests with the client that the action receives.";
        Assert.Equal("The action sent no request to tenant 'aa'" + end, await RefusalAsync(client, static _ => Task.CompletedTask).ConfigureAwait(false));
        var outer = client.ForTenant("bb");
        Assert.Equal("The action sent no request to tenant 'aa'" + end, await RefusalAsync(client, _ => outer.PostJsonAsync("/correct/same")).ConfigureAwait(false));
        Assert.Equal(
            "No request of tenant 'aa' got a 2xx response (POST /moved answered 302)" + end,
            await RefusalAsync(client, static tenant => tenant.PostJsonAsync("/moved")).ConfigureAwait(false));

        await TenantLeak.AssertNoneAsync(client, "aa", "bb", static tenant => tenant.PostJsonAsync("/correct-and-moved/same")).ConfigureAwait(false);
    });

    [DatabaseTheory]
    [InlineData("sqlite")]
    public Task CheckNamesTheFakesThatAreMissing(string driver) => RunAsync(
        driver,
        async client =>
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => TenantLeak.AssertNoneAsync(client, "aa", "bb", PostTo("/correct"))).ConfigureAwait(false);
            Assert.Contains("Register FilesystemFake, QueueFake, BroadcastFake for this test", error.Message, StringComparison.Ordinal);
        },
        static services => CacheFake.Register(services));

    private static Func<TestClient, TenantProbe, Task> PostTo(string path) =>
        (client, tenant) => client.PostJsonAsync($"{path}/{tenant.Marker}");

    private static async Task<string> RefusalAsync(TestClient client, Func<TestClient, Task> action) =>
        (await Assert.ThrowsAsync<TestAssertionException>(() => TenantLeak.AssertNoneAsync(client, "aa", "bb", action)).ConfigureAwait(false)).Message;

    /// <summary>Returns the leaks of the failure message, with a star for each random marker.</summary>
    private static async Task<string> FindLeakAsync(TestClient client, string first, string second, Func<TestClient, TenantProbe, Task> action)
    {
        var markers = new List<string>();
        var error = await Assert.ThrowsAsync<TestAssertionException>(() => TenantLeak.AssertNoneAsync(client, first, second, (own, tenant) =>
        {
            markers.Add(tenant.Marker);
            return action(own, tenant);
        })).ConfigureAwait(false);
        var lines = error.Message.Split(Environment.NewLine + "- ");
        Assert.Equal($"Data crossed between tenant '{first}' and tenant '{second}':", lines[0]);
        return markers.Aggregate(string.Join('\n', lines[1..]), static (text, marker) => text.Replace(marker, "*", StringComparison.Ordinal));
    }

    private static Task RunAsync(string driver, Func<TestClient, Task> test, Action<IServiceCollection>? fakes = null) => TenancyDrivers.RunAsync(driver, async workspace =>
    {
        await workspace.CreateTenantsAsync("aa", "bb").ConfigureAwait(false);
        var app = await TenancyWebApp.StartAsync(
            workspace,
            services =>
            {
                services.AddSingleton<List<string>>();
                (fakes ?? RegisterFakes)(services);
            },
            controllers: [typeof(LeakyController)]).ConfigureAwait(false);
        await using var lifetime = app.ConfigureAwait(false);
        using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { BaseAddress = new Uri(app.Web.Urls.Single()) };
        await test(new TestClient(http, app.Web.Services)).ConfigureAwait(false);
    });

    private static void RegisterFakes(IServiceCollection services)
    {
        CacheFake.Register(services);
        FilesystemFake.Register(services);
        QueueFake.Register(services);
        BroadcastFake.Register(services);
    }
}
