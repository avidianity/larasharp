using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Feature.Tenancy.OAuth;

/// <summary>Uses the access tokens of each tenant on a shared host, where nobody can sign in.</summary>
public sealed class SharedHostOAuthTests
{
    private const string Host = "api.example.com";
    private const string Second = "second.example.com";
    private static readonly (string, string) CodeOfC = ("X-Customer", "cc");

    [Fact]
    public async Task AccessTokenNamesItsTenant()
    {
        var app = await StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        await app.Workspace.RunAsync("tenant:hostname", "aa", "--add=" + Second);
        foreach (var code in (string[])["aa", "bb"])
        {
            var (access, refresh) = await new TenantOAuthBrowser(app.Web, code + ".example.com").SignInAsync(await app.CreateClientAsync(code));
            var token = ("Authorization", "Bearer " + access);
            Assert.Equal($"{code}:{code}", await app.Web.GetAsync(Host, "/tenant", token));
            Assert.Equal("7", await app.Web.GetAsync(Host, "/api/orders", token));
            Assert.Equal("401", await app.Web.GetAsync(Host, "/api/orders", ("Authorization", "Bearer " + access[..^3] + "AAA")));
            Assert.Equal("401", await app.Web.GetAsync(Host, "/api/orders", ("Authorization", "Bearer " + refresh)));
        }

        // Each hostname is its own issuer, so a token of the second hostname needs a page there.
        var second = await new TenantOAuthBrowser(app.Web, Second).SignInAsync(await app.CreateClientAsync("aa"));
        var header = ("Authorization", "Bearer " + second.Access);
        Assert.Equal("7", await app.Web.GetAsync(Host, "/api/orders", header, ("Origin", "https://" + Second)));
        Assert.Equal("401", await app.Web.GetAsync(Host, "/api/orders", header));
    }

    [Fact]
    public async Task SignInIsExplainedOnTheSharedHost()
    {
        var app = await StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        foreach (var path in (string[])["/.well-known/oauth-authorization-server", "/oauth/jwks", "/oauth/authorize?client_id=x"])
        {
            foreach (var headers in ((string, string)[][])[[], [("Origin", "https://aa.example.com")]])
            {
                var (status, body, _) = await app.Web.SendAsync("GET", Host, path, headers);
                Assert.Equal(404, status);
                Assert.Equal("OAuth works on the hostname of each tenant, not on this shared address.", TenantOAuthBrowser.Json(body, "message"));
            }
        }
    }

    [Fact]
    public async Task TenantWithoutAHostnameIsRefusedAndNotBroken()
    {
        var app = await StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        await app.Workspace.RunAsync("tenant:create", "cc");
        var (access, _) = await new TenantOAuthBrowser(app.Web, "aa.example.com").SignInAsync(await app.CreateClientAsync("aa"));

        Assert.Equal("cc:cc", await app.Web.GetAsync(Host, "/tenant", CodeOfC));
        foreach (var headers in ((string, string)[][])[[CodeOfC], [CodeOfC, ("Authorization", "Bearer 7")]])
        {
            var api = await app.Web.SendAsync("GET", Host, "/api/orders", headers);
            Assert.Equal(401, api.Status);
            Assert.DoesNotContain("resource_metadata", api.Response.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
            var mcp = await app.Web.SendAsync("POST", Host, "/mcp/orders", headers);
            Assert.Equal(401, mcp.Status);
            Assert.StartsWith("Bearer", mcp.Response.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("resource_metadata", mcp.Response.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
        }

        var signedIn = await app.Web.SendAsync("POST", Host, "/mcp/signed-in", CodeOfC, (TenancyWebApp.UserHeader, "7"));
        Assert.Equal(401, signedIn.Status);
        Assert.Equal("400", await app.Web.GetAsync(Host, "/tenant", CodeOfC, ("Authorization", "Bearer " + access)));
        Assert.Equal("403", (await app.Web.SendAsync("POST", Host, "/mcp/orders", CodeOfC, ("Origin", "https://unknown.example.com"))).Status.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("404", await app.Web.GetAsync(Host, "/.well-known/oauth-protected-resource/mcp/orders", CodeOfC));
    }

    private static Task<TenantOAuthApp> StartAsync() =>
        TenantOAuthApp.StartAsync(environment: $"TENANCY_SHARED_HOSTS={Host}\nTENANCY_HEADER=X-Customer\n");
}
