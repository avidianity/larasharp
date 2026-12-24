using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Http;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Feature.Tenancy;

/// <summary>Sends test requests as a tenant with the test client of the framework.</summary>
public sealed class TenantClientTests
{
    private static CancellationToken Token => TenancyWorkspace.Token;

    [Fact]
    public async Task ClientSendsRequestsAsTheChosenTenantOrHost()
    {
        var app = await TenancyWebApp.StartWithTenantsAsync("aa", "bb");
        await using var appLifetime = app.ConfigureAwait(true);
        await app.Workspace.RunAsync("tenant:hostname", "aa", "--add=a-second.example.com");
        using var http = new HttpClient { BaseAddress = new Uri(app.Web.Urls.Single()) };
        var client = new TestClient(http, app.Web.Services);
        var asA = client.ForTenant("aa");

        (await client.GetAsync("/tenant", Token)).AssertNotFound();
        (await asA.GetAsync("/tenant", Token)).AssertOk().AssertSee("aa:aa");
        (await asA.WithHeader("X-Other", "1").AcceptJson().GetJsonAsync("/tenant", Token)).AssertOk().AssertSee("aa:aa");
        (await asA.ForTenant("bb").GetAsync("/tenant", Token)).AssertOk().AssertSee("bb:bb");
        (await asA.ForHost("bb.example.com").GetAsync("/tenant", Token)).AssertOk().AssertSee("bb:bb");
        (await asA.ForHost("admin.example.com").GetAsync("/central", Token)).AssertOk().AssertSee("none");
        (await client.ForHost("bb.example.com").ForTenant("aa").GetAsync("/tenant", Token)).AssertOk().AssertSee("aa:aa");
    }

    [Fact]
    public async Task UnusableTenantIsExplained()
    {
        var app = await TenancyWebApp.StartWithTenantsAsync("aa");
        await using var appLifetime = app.ConfigureAwait(true);
        await app.Workspace.RunAsync("tenant:create", "bb");
        using var http = new HttpClient { BaseAddress = new Uri(app.Web.Urls.Single()) };
        var client = new TestClient(http, app.Web.Services);

        Assert.Equal(
            "There is no tenant 'cc'. Run 'tenant:create cc --hostname=<hostname>' on the database of the test.",
            (await Assert.ThrowsAsync<TenancyException>(() => client.ForTenant("cc").GetAsync("/tenant", Token))).Message);
        Assert.Equal(
            "Tenant 'bb' has no hostname. Run 'tenant:hostname bb --add=<hostname>'.",
            (await Assert.ThrowsAsync<TenancyException>(() => client.ForTenant("bb").GetAsync("/tenant", Token))).Message);
    }

    [Fact]
    public async Task ApplicationWithoutTheTenancyPackageIsExplained()
    {
        await using var app = TestApi.Create();
        var client = await app.StartTestClientAsync(TestApi.Cancellation);
        Assert.Equal(
            "This application has no tenants. Register TenancyServiceProvider to use ForTenant.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => client.ForTenant("aa").GetAsync("/", Token))).Message);
    }
}
