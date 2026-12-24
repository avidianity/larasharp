using Larasharp.Framework.Authentication;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Feature.Tenancy;

/// <summary>Issues every kind of credential in one place and tries it in every other place.</summary>
public sealed class TenantCredentialTests
{
    private const string Central = "admin.example.com";
    private static readonly string[] Hosts = ["aa.example.com", "bb.example.com", Central];

    [Fact]
    public async Task CredentialWorksOnlyWhereItWasIssued()
    {
        var (workspace, app) = await StartAsync();
        await using var workspaceLifetime = workspace.ConfigureAwait(true);
        await using var appLifetime = app.ConfigureAwait(true);
        List<string> leaks = [];

        foreach (var kind in TenantCredentialsController.Kinds)
        {
            foreach (var issuer in Hosts)
            {
                var value = await IssueAsync(app, issuer, kind);
                foreach (var host in Hosts.OrderBy(host => host == issuer))
                {
                    if (await IsAcceptedAsync(app, host, kind, value) != (host == issuer))
                        leaks.Add($"{kind} of {issuer} on {host}");
                }
            }
        }

        Assert.Empty(leaks);
    }

    [Fact]
    public async Task RevocationAndReuseStayInOneTenant()
    {
        var (workspace, app) = await StartAsync();
        await using var workspaceLifetime = workspace.ConfigureAwait(true);
        await using var appLifetime = app.ConfigureAwait(true);
        var access = await IssueAsync(app, Hosts[0], "access");
        var refresh = await IssueAsync(app, Hosts[0], "refresh");

        foreach (var host in Hosts[1..])
        {
            await RevokeAsync(app, host, access);
            await RevokeAsync(app, host, refresh);
        }

        Assert.True(await IsAcceptedAsync(app, Hosts[0], "access", access));
        Assert.True(await IsAcceptedAsync(app, Hosts[0], "refresh", refresh));
        Assert.False(await IsAcceptedAsync(app, Hosts[0], "refresh", refresh));

        await RevokeAsync(app, Hosts[0], access);
        Assert.False(await IsAcceptedAsync(app, Hosts[0], "access", access));
    }

    [Fact]
    public async Task TokenStopsWithItsTenantAndReturnsWithIt()
    {
        var (workspace, app) = await StartAsync();
        await using var workspaceLifetime = workspace.ConfigureAwait(true);
        await using var appLifetime = app.ConfigureAwait(true);
        var token = ("Authorization", "Bearer " + await IssueAsync(app, Hosts[0], "access"));
        Assert.Equal("7", await app.GetAsync(Hosts[0], "/credentials/user", token));

        await workspace.RunAsync("tenant:pause", "aa");
        Assert.Equal("503", await app.GetAsync(Hosts[0], "/credentials/user", token));
        Assert.Equal("none", await app.GetAsync(Hosts[1], "/credentials/user", token));
        await workspace.RunAsync("tenant:resume", "aa");
        Assert.Equal("7", await app.GetAsync(Hosts[0], "/credentials/user", token));

        await workspace.RunAsync("tenant:hostname", "aa", "--add=second.example.com");
        Assert.Equal("7", await app.GetAsync("second.example.com", "/credentials/user", token));
        await workspace.RunAsync("tenant:hostname", "aa", "--remove=second.example.com");
        await workspace.RunAsync("tenant:hostname", "bb", "--add=second.example.com");
        Assert.Equal("none", await app.GetAsync("second.example.com", "/credentials/user", token));

        await workspace.RunAsync("tenant:close", "aa");
        Assert.Equal("404", await app.GetAsync(Hosts[0], "/credentials/user", token));
        Assert.Equal("none", await app.GetAsync(Central, "/central-credentials/user", token));
    }

    private static async Task<(TenancyWorkspace Workspace, TenancyWebApp App)> StartAsync()
    {
        var workspace = await TenancyWorkspace.CreateAsync(environment: "JWT_SECRET=" + new string('k', 48)).ConfigureAwait(false);
        await workspace.CreateTenantsAsync("aa", "bb").ConfigureAwait(false);
        return (workspace, await TenancyWebApp.StartAsync(
            workspace,
            services =>
            {
                services.AddTransient(provider => new TenantCredentialsController(provider));
                services.AddTransient(provider => new CentralCredentialsController(provider));
            },
            controllers: [typeof(TenantCredentialsController), typeof(CentralCredentialsController)],
            modules: new JwtAuthenticationServiceProvider()).ConfigureAwait(false));
    }

    private static async Task<string> IssueAsync(TenancyWebApp app, string host, string kind)
    {
        var value = await app.GetAsync(host, TenantCredentialsController.PathFor(host) + kind).ConfigureAwait(false);
        Assert.True(value.Length > 20, value);
        return value;
    }

    private static async Task<bool> IsAcceptedAsync(TenancyWebApp app, string host, string kind, string value) =>
        await app.GetAsync(host, $"{TenantCredentialsController.PathFor(host)}{kind}/check", (TenantCredentialsController.ValueHeader, value)).ConfigureAwait(false) == "true";

    private static async Task RevokeAsync(TenancyWebApp app, string host, string token) =>
        Assert.Equal("done", await app.GetAsync(host, TenantCredentialsController.PathFor(host) + "revoke/token", (TenantCredentialsController.ValueHeader, token)).ConfigureAwait(false));
}
