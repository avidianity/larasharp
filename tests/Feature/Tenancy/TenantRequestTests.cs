using Larasharp.Framework.Http;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Tests.Support.Tenancy;
using Microsoft.AspNetCore.HttpOverrides;
using Xunit;

namespace Larasharp.Tests.Feature.Tenancy;

public sealed class TenantRequestTests
{
    private const string Admin = "admin.example.com";

    [Theory]
    [InlineData("aa.example.com", "aa:aa")]
    [InlineData("AA.Example.COM", "aa:aa")]
    [InlineData("aa.example.com:8443", "aa:aa")]
    [InlineData("aa.example.com.", "aa:aa")]
    [InlineData("xn--mnchen-3ya.example.com", "aa:aa")]
    [InlineData("bb.example.com", "bb:bb")]
    [InlineData("cc.example.com", "404")]
    [InlineData("example.com", "404")]
    [InlineData("a.aa.example.com", "404")]
    [InlineData("127.0.0.1", "404")]
    [InlineData("[::1]:80", "404")]
    [InlineData(Admin, "404")]
    public async Task HostnameSelectsTheTenant(string host, string expected)
    {
        var workspace = await TenancyWorkspace.CreateAsync();
        await using var workspaceLifetime = workspace.ConfigureAwait(true);
        await workspace.CreateTenantsAsync("aa", "bb");
        await workspace.RunAsync("tenant:hostname", "aa", "--add=München.example.com");
        var app = await TenancyWebApp.StartAsync(workspace);
        await using var appLifetime = app.ConfigureAwait(true);

        Assert.Equal(expected, await app.GetAsync(host, "/tenant"));
    }

    [Fact]
    public async Task StatusDecidesTheAnswerAndUnknownHostsGetNoHint()
    {
        var workspace = await TenancyWorkspace.CreateAsync();
        await using var workspaceLifetime = workspace.ConfigureAwait(true);
        await workspace.CreateTenantsAsync("active", "paused", "closed", "started");
        await workspace.RunAsync("tenant:pause", "paused");
        await workspace.RunAsync("tenant:close", "closed");
        await workspace.UseAsync(services => services.GetRequiredService<Framework.Database.Contracts.IDatabaseManager>().Connection().ExecuteAsync(
            Framework.Database.SqlQuery.Raw("update tenants set status = 'provisioning' where code = 'started'"), TenancyWorkspace.Token));
        var app = await TenancyWebApp.StartAsync(workspace);
        await using var appLifetime = app.ConfigureAwait(true);

        var active = await app.SendAsync("GET", "active.example.com", "/nothing");
        var paused = await app.SendAsync("GET", "paused.example.com", "/tenant");
        var closed = await app.SendAsync("GET", "closed.example.com", "/tenant");
        var started = await app.SendAsync("GET", "started.example.com", "/tenant");
        var unknown = await app.SendAsync("GET", "unknown.example.com", "/tenant");

        Assert.Equal([503, 404, 503, 404, 404], new[] { paused, closed, started, unknown, active }.Select(answer => answer.Status));
        Assert.Equal("30", paused.Response.Headers.RetryAfter!.ToString());
        Assert.Null(started.Response.Headers.RetryAfter);
        Assert.Contains("service_unavailable", paused.Body, StringComparison.Ordinal);
        Assert.Contains("not_found", unknown.Body, StringComparison.Ordinal);
        Assert.Equal(WithoutRequestId(active), WithoutRequestId(unknown));
        Assert.Equal(WithoutRequestId(closed), WithoutRequestId(unknown));

        await workspace.RunAsync("tenant:resume", "paused");
        Assert.Equal("paused:paused", await app.GetAsync("paused.example.com", "/tenant"));
    }

    [Fact]
    public async Task CentralRoutesAndHealthRoutesHaveTheirOwnHosts()
    {
        var workspace = await TenancyWorkspace.CreateAsync();
        await using var workspaceLifetime = workspace.ConfigureAwait(true);
        await workspace.CreateTenantsAsync("aa");
        var app = await TenancyWebApp.StartAsync(workspace);
        await using var appLifetime = app.ConfigureAwait(true);

        Assert.Equal("none", await app.GetAsync("ADMIN.example.com:80", "/central"));
        Assert.Equal("404", await app.GetAsync("aa.example.com", "/central"));
        Assert.Equal("404", await app.GetAsync("unknown.example.com", "/central"));
        Assert.Equal("500", await app.GetAsync(Admin, "/central/database"));
        Assert.Equal("404", await app.GetAsync(Admin, "/nothing"));
        foreach (var host in new[] { Admin, "aa.example.com", "unknown.example.com", "127.0.0.1" })
            Assert.Equal("ok", await app.GetAsync(host, "/health"));
    }

    [Fact]
    public async Task HeaderIsIgnoredUntilItIsConfigured()
    {
        var workspace = await TenancyWorkspace.CreateAsync();
        await using var workspaceLifetime = workspace.ConfigureAwait(true);
        await workspace.CreateTenantsAsync("aa", "bb");
        var app = await TenancyWebApp.StartAsync(workspace);
        await using var appLifetime = app.ConfigureAwait(true);

        Assert.Equal("aa:aa", await app.GetAsync("aa.example.com", "/tenant", ("X-Tenant", "bb")));
        Assert.Equal("404", await app.GetAsync("internal", "/tenant", ("X-Tenant", "bb")));
    }

    [Fact]
    public async Task HeaderSelectsATenantAndNeverOverridesTheHostname()
    {
        var workspace = await TenancyWorkspace.CreateAsync(environment: "TENANCY_HEADER=X-Tenant");
        await using var workspaceLifetime = workspace.ConfigureAwait(true);
        await workspace.CreateTenantsAsync("aa", "bb");
        var app = await TenancyWebApp.StartAsync(workspace);
        await using var appLifetime = app.ConfigureAwait(true);

        Assert.Equal("bb:bb", await app.GetAsync("internal", "/tenant", ("X-Tenant", "bb")));
        Assert.Equal("aa:aa", await app.GetAsync("aa.example.com", "/tenant", ("X-Tenant", "aa")));
        Assert.Equal("aa:aa", await app.GetAsync("aa.example.com", "/tenant"));
        Assert.Equal("400", await app.GetAsync("aa.example.com", "/tenant", ("X-Tenant", "bb")));
        Assert.Equal("400", await app.GetAsync("internal", "/tenant", ("X-Tenant", "aa"), ("X-Tenant", "bb")));
        Assert.Equal("404", await app.GetAsync("aa.example.com", "/tenant", ("X-Tenant", "zz")));
        Assert.Equal("404", await app.GetAsync("aa.example.com", "/tenant", ("X-Tenant", "AA")));
        Assert.Equal("404", await app.GetAsync(Admin, "/tenant", ("X-Tenant", "aa")));
    }

    [Fact]
    public async Task ApplicationResolverAddsAWayToFindTheTenant()
    {
        var workspace = await TenancyWorkspace.CreateAsync();
        await using var workspaceLifetime = workspace.ConfigureAwait(true);
        await workspace.CreateTenantsAsync("aa", "bb");
        var app = await TenancyWebApp.StartAsync(
            workspace, services => services.AddScoped<ITenantResolver>(provider => new QueryTenantResolver(provider.GetRequiredService<ITenantStore>())));
        await using var appLifetime = app.ConfigureAwait(true);

        Assert.Equal("bb:bb", await app.GetAsync("internal", "/tenant?tenant=bb"));
        Assert.Equal("400", await app.GetAsync("aa.example.com", "/tenant?tenant=bb"));
        Assert.Equal("404", await app.GetAsync("internal", "/tenant"));
    }

    [Theory]
    [InlineData(true, "bb:bb")]
    [InlineData(false, "aa:aa")]
    public async Task ForwardedHostCountsOnlyFromATrustedProxy(bool isTrusted, string expected)
    {
        var workspace = await TenancyWorkspace.CreateAsync();
        await using var workspaceLifetime = workspace.ConfigureAwait(true);
        await workspace.CreateTenantsAsync("aa", "bb");
        var app = await TenancyWebApp.StartAsync(workspace, services =>
        {
            if (isTrusted)
                services.Configure<HttpOptions>(options => options.ForwardedHeaders = forwarded => forwarded.ForwardedHeaders = ForwardedHeaders.XForwardedHost);
        });
        await using var appLifetime = app.ConfigureAwait(true);

        Assert.Equal(expected, await app.GetAsync("aa.example.com", "/tenant", ("X-Forwarded-Host", "bb.example.com:443")));
    }

    [Fact]
    public async Task ServerRefusesToStartWithoutTheMiddleware()
    {
        var workspace = await TenancyWorkspace.CreateAsync();
        await using var workspaceLifetime = workspace.ConfigureAwait(true);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => TenancyWebApp.StartAsync(workspace, withMiddleware: false));

        Assert.Contains("Call 'pipeline.UseTenancy();' first in 'WithMiddleware'", error.Message, StringComparison.Ordinal);
    }

    private static string WithoutRequestId((int Status, string Body, HttpResponseMessage Response) answer) =>
        answer.Body.Replace(answer.Response.Headers.GetValues("X-Request-Id").Single(), "", StringComparison.Ordinal);
}
