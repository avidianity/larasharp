using Larasharp.Framework.OAuth;
using Larasharp.Framework.OAuth.Contracts;
using Larasharp.Tests.Support.OAuth;
using Larasharp.Tests.Support.Tenancy;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Feature.Tenancy.OAuth;

/// <summary>Treats each tenant as its own authorization server and tries everything of one on the other.</summary>
public sealed class TenantOAuthTests
{
    private const string A = "aa.example.com";
    private const string B = "bb.example.com";
    private const string Central = "admin.example.com";
    private static readonly string[] Callbacks = [OAuthBrowser.Callback];

    [Fact]
    public async Task TokensWorkOnlyOnTheServerThatIssuedThem()
    {
        var app = await TenantOAuthApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        var clients = (A: await app.CreateClientAsync("aa"), B: await app.CreateClientAsync("bb"));
        var (access, refresh) = await new TenantOAuthBrowser(app.Web, A).SignInAsync(clients.A);
        var header = ("Authorization", "Bearer " + access);

        Assert.Equal("7", await app.Web.GetAsync(A, "/api/orders", header));
        Assert.Equal("401", await app.Web.GetAsync(B, "/api/orders", header));
        Assert.Equal("404", await app.Web.GetAsync(Central, "/api/orders", header));

        foreach (var client in (string[])[clients.A, clients.B])
            Assert.NotEqual(200, (await TenantOAuthBrowser.RefreshAsync(app.Web, B, client, refresh)).Status);
        Assert.NotEqual(200, (await TenantOAuthBrowser.RefreshAsync(app.Web, Central, clients.A, refresh)).Status);
        await new TenantOAuthBrowser(app.Web, B).PostAsync(B, "/oauth/revoke", new() { ["client_id"] = clients.B, ["token"] = refresh });
        Assert.Equal(200, (await TenantOAuthBrowser.RefreshAsync(app.Web, A, clients.A, refresh)).Status);
        Assert.Equal(400, (await TenantOAuthBrowser.RefreshAsync(app.Web, A, clients.A, refresh)).Status);
    }

    [Fact]
    public async Task ClientsRequestsAndCodesAreUnknownToAnotherTenant()
    {
        var app = await TenantOAuthApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        var clients = (A: await app.CreateClientAsync("aa"), B: await app.CreateClientAsync("bb"));
        var browser = new TenantOAuthBrowser(app.Web, A);
        var id = await browser.BeginAsync(clients.A);

        Assert.NotEqual(200, (await browser.OpenAsync(id, B)).Status);
        var (status, token) = await browser.OpenAsync(id);
        Assert.Equal(200, status);
        Assert.NotEqual(200, (await browser.ApproveAsync(id, token, B)).Status);
        Assert.Equal(403, (await browser.ApproveAsync(id, token, origin: "https://" + B)).Status);
        Assert.Equal(403, (await browser.ApproveAsync(id, token, origin: "https://" + Central)).Status);

        var code = await browser.GetCodeAsync(clients.A);
        foreach (var client in (string[])[clients.A, clients.B])
            Assert.NotEqual(200, (await browser.RedeemAsync(client, code, B)).Status);
        Assert.Equal(200, (await browser.RedeemAsync(clients.A, code)).Status);

        var unknown = await app.Web.SendAsync("GET", B, "/oauth/authorize?response_type=code&client_id=" + clients.A);
        Assert.NotEqual(302, unknown.Status);
    }

    [Fact]
    public async Task MetadataNamesTheHostOfTheRequest()
    {
        var app = await TenantOAuthApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        await app.Workspace.RunAsync("tenant:hostname", "aa", "--add=second.example.com");

        foreach (var host in (string[])[A, B, "second.example.com"])
        {
            var (status, body, _) = await app.Web.SendAsync("GET", host, "/.well-known/oauth-authorization-server");
            Assert.Equal(200, status);
            Assert.Equal("https://" + host, TenantOAuthBrowser.Json(body, "issuer"));
            Assert.Equal($"https://{host}/oauth/token", TenantOAuthBrowser.Json(body, "token_endpoint"));
            Assert.DoesNotContain(Central, body, StringComparison.Ordinal);
            var challenge = (await app.Web.SendAsync("GET", host, "/api/orders")).Response.Headers.WwwAuthenticate.ToString();
            Assert.Contains($"resource_metadata=\"https://{host}/.well-known/oauth-protected-resource/api\"", challenge, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CentralHostHasNoAuthorizationServer(bool isCentral)
    {
        var app = await TenantOAuthApp.StartAsync(isCentral: isCentral);
        await using var appLifetime = app.ConfigureAwait(true);

        foreach (var path in (string[])["/.well-known/oauth-authorization-server", "/oauth/jwks", "/oauth/authorize?client_id=x"])
            Assert.Equal("404", await app.Web.GetAsync(Central, path));
        Assert.Equal(404, (await new TenantOAuthBrowser(app.Web, Central).PostAsync(Central, "/oauth/token", [])).Status);
    }

    [Fact]
    public async Task RemovedHostnameEndsItsGrantsAndPauseOnlyStopsThem()
    {
        var app = await TenantOAuthApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        const string second = "second.example.com";
        await app.Workspace.RunAsync("tenant:hostname", "aa", "--add=" + second);
        var client = await app.CreateClientAsync("aa");
        var removed = await new TenantOAuthBrowser(app.Web, second).SignInAsync(client);
        var kept = await new TenantOAuthBrowser(app.Web, A).SignInAsync(client);
        Assert.Equal("401", await app.Web.GetAsync(A, "/api/orders", ("Authorization", "Bearer " + removed.Access)));

        await app.Workspace.RunAsync("tenant:hostname", "aa", "--remove=" + second);
        var (status, body) = await TenantOAuthBrowser.RefreshAsync(app.Web, A, client, removed.Refresh);
        Assert.Equal((400, "invalid_grant"), (status, TenantOAuthBrowser.Json(body, "error")));

        await app.Workspace.RunAsync("tenant:pause", "aa");
        Assert.Equal(503, (await TenantOAuthBrowser.RefreshAsync(app.Web, A, client, kept.Refresh)).Status);
        await app.Workspace.RunAsync("tenant:resume", "aa");
        Assert.Equal("7", await app.Web.GetAsync(A, "/api/orders", ("Authorization", "Bearer " + kept.Access)));
        Assert.Equal(200, (await TenantOAuthBrowser.RefreshAsync(app.Web, A, client, kept.Refresh)).Status);
    }

    [Fact]
    public async Task RegistrationAndRevocationTouchOneTenant()
    {
        var app = await TenantOAuthApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        using var registration = JsonContent.Create(new Dictionary<string, object>
        {
            ["client_name"] = "Agent",
            ["redirect_uris"] = Callbacks,
            ["token_endpoint_auth_method"] = "none",
            ["grant_types"] = OAuthGrantTypes.All[..2],
        });
        var (status, body, _) = await app.Web.SendAsync("POST", A, "/oauth/register", registration);
        Assert.True(status == 201, body);
        var id = TenantOAuthBrowser.Json(body, "client_id");

        await TenancyWorkspace.InTenantAsync(app.Web.Web.Services, "bb", async services =>
        {
            var clients = services.GetRequiredService<IOAuthClients>();
            Assert.Empty(await clients.ListAsync(TenancyWorkspace.Token).ConfigureAwait(false));
            Assert.False(await clients.RevokeAsync(id, TenancyWorkspace.Token).ConfigureAwait(false));
        });
        var (access, _) = await new TenantOAuthBrowser(app.Web, A).SignInAsync(id);
        Assert.Contains("active", await app.Workspace.RunAsync("tenant:run", "aa", "--", "oauth:clients"), StringComparison.Ordinal);
        Assert.DoesNotContain(id, await app.Workspace.RunAsync("tenant:run", "bb", "--", "oauth:clients"), StringComparison.Ordinal);
        await app.Workspace.RunAsync("tenant:run", "aa", "--", "oauth:revoke", id);
        Assert.Equal("401", await app.Web.GetAsync(A, "/api/orders", ("Authorization", "Bearer " + access)));
    }

    [Fact]
    public async Task McpServerBelongsToTheHostOfTheTenant()
    {
        var app = await TenantOAuthApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        var (access, _) = await new TenantOAuthBrowser(app.Web, A).SignInAsync(await app.CreateClientAsync("aa"), "/mcp/orders");

        Assert.Contains("tool of aa", (await CallToolAsync(app.Web, A, access, "https://" + A)).Body, StringComparison.Ordinal);
        Assert.Equal(403, (await CallToolAsync(app.Web, A, access, "https://" + B)).Status);
        Assert.Equal(403, (await CallToolAsync(app.Web, A, access, "https://" + Central)).Status);
        Assert.Equal(401, (await CallToolAsync(app.Web, B, access, "https://" + B)).Status);
        Assert.Equal(404, (await CallToolAsync(app.Web, Central, access, "https://" + Central)).Status);
    }

    [Fact]
    public async Task McpMetadataNamesOnlyTheHostOfTheRequest()
    {
        const string path = "/.well-known/oauth-protected-resource/mcp/orders";
        var app = await TenantOAuthApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);

        foreach (var (host, other) in ((string, string)[])[(A, B), (B, A), (A, B)])
        {
            var (status, metadata, _) = await app.Web.SendAsync("GET", host, path);
            Assert.Equal(200, status);
            Assert.Equal($"https://{host}/mcp/orders", TenantOAuthBrowser.Json(metadata, "resource"));
            Assert.Equal($"[\"https://{host}\",\"https://login.partner.example\"]", TenantOAuthBrowser.Json(metadata, "authorization_servers"));
            Assert.DoesNotContain(other, metadata, StringComparison.Ordinal);
            Assert.DoesNotContain(Central, metadata, StringComparison.Ordinal);

            var refused = await app.Web.SendAsync("POST", host, "/mcp/orders");
            Assert.Equal(401, refused.Status);
            Assert.Contains($"resource_metadata=\"https://{host}{path}\"", refused.Response.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
        }

        var central = await app.Web.SendAsync("GET", Central, path);
        Assert.Equal(404, central.Status);
        Assert.DoesNotContain("authorization_servers", central.Body, StringComparison.Ordinal);
    }

    private static async Task<(int Status, string Body)> CallToolAsync(TenancyWebApp app, string host, string token, string origin)
    {
        using var content = new StringContent(
            """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"tenant-name"}}""", Encoding.UTF8, "application/json");
        var (status, body, _) = await app.SendAsync(
            "POST", host, "/mcp/orders", content,
            ("Accept", "application/json, text/event-stream"), ("Authorization", "Bearer " + token), ("Origin", origin)).ConfigureAwait(false);
        return (status, body);
    }
}
