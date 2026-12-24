using Larasharp.Tests.Support.Tenancy;
using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Feature.Tenancy;

/// <summary>Sends the same request to two tenants and checks that they never share an answer, a limit, or a file.</summary>
public sealed class TenantIsolationTests
{
    private static readonly string[] Hosts = ["aa.example.com", "bb.example.com"];

    [Fact]
    public async Task SameUserSameKeysAndSamePathsStaySeparate()
    {
        var app = await TenancyWebApp.StartWithTenantsAsync("aa", "bb");
        await using var appLifetime = app.ConfigureAwait(true);
        (string, string)[] sameCall = [(TenancyWebApp.UserHeader, "1"), ("Idempotency-Key", "same")];

        foreach (var host in Hosts)
        {
            var code = host[..2];
            var first = await app.SendAsync("POST", host, "/items/1/same", sameCall);
            var second = await app.SendAsync("POST", host, "/items/1/same", sameCall);
            Assert.Equal((200, code), (first.Status, first.Body.Trim('"')));
            Assert.Equal((200, code), (second.Status, second.Body.Trim('"')));
            Assert.False(first.Response.Headers.Contains("Idempotent-Replayed"));
            Assert.True(second.Response.Headers.Contains("Idempotent-Replayed"));

            Assert.Equal("none", await app.GetAsync(host, "/cache/key"));
            Assert.Equal("true", (await app.SendAsync("PUT", host, "/cache/key/" + code)).Body);
            Assert.Equal("false", (await app.SendAsync("PUT", host, "/cache/key/again")).Body);
            Assert.Equal("[\"same\"]", (await app.SendAsync("GET", host, "/items")).Body);
        }

        foreach (var host in Hosts)
            Assert.Equal(host[..2], await app.GetAsync(host, "/cache/key"));
    }

    [Fact]
    public async Task UserOfARequestIsUnknownToAnotherTenant()
    {
        var app = await TenancyWebApp.StartWithTenantsAsync("aa", "bb");
        await using var appLifetime = app.ConfigureAwait(true);

        Assert.Equal("7,7,none,none,7", await app.GetAsync(Hosts[0], "/actor/bb", (TenancyWebApp.UserHeader, "7")));
        Assert.Equal("none,none,none,none,none", await app.GetAsync(Hosts[0], "/actor/bb"));
    }

    [Fact]
    public async Task RateLimitOfOneTenantDoesNotBlockAnother()
    {
        var app = await TenancyWebApp.StartWithTenantsAsync("aa", "bb");
        await using var appLifetime = app.ConfigureAwait(true);

        for (var call = 0; call < 10; call++)
            Assert.Equal("aa", await app.GetAsync(Hosts[0], "/limited"));
        Assert.Equal("429", await app.GetAsync(Hosts[0], "/limited"));
        Assert.Equal("bb", await app.GetAsync(Hosts[1], "/limited"));
    }

    [Fact]
    public async Task SignedUrlOpensOnlyTheFileOfItsTenant()
    {
        var app = await TenancyWebApp.StartWithTenantsAsync("aa", "bb");
        await using var appLifetime = app.ConfigureAwait(true);
        List<string> links = [];
        foreach (var host in Hosts)
            links.Add(new Uri(JsonSerializer.Deserialize<string>((await app.SendAsync("PUT", host, "/disk/same.txt")).Body)!).PathAndQuery);

        Assert.Equal("file of aa", await app.GetAsync(Hosts[0], links[0]));
        Assert.Equal("file of bb", await app.GetAsync(Hosts[1], links[1]));
        Assert.Equal("404", await app.GetAsync(Hosts[1], links[0]));
        Assert.Equal("404", await app.GetAsync(Hosts[0], links[1]));
        Assert.StartsWith("/files/~iso/", links[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task FileUrlsUseTheHostOfTheRequestAndOpen()
    {
        var app = await TenancyWebApp.StartWithTenantsAsync("aa", "bb");
        await using var appLifetime = app.ConfigureAwait(true);
        await app.Workspace.RunAsync("tenant:hostname", "aa", "--add=second.example.com");

        foreach (var host in (string[])[.. Hosts, "second.example.com"])
        {
            foreach (var kind in (string[])["disk", "public"])
            {
                var link = new Uri(JsonSerializer.Deserialize<string>((await app.SendAsync("PUT", host, $"/{kind}/{kind}.txt")).Body)!);
                Assert.Equal((host, 443, "https"), (link.Host, link.Port, link.Scheme));
                Assert.Equal("file of " + (host == Hosts[1] ? "bb" : "aa"), await app.GetAsync(link.Host, link.PathAndQuery));
                Assert.Equal(host == Hosts[1] ? "404" : "file of aa", await app.GetAsync(Hosts[0], link.PathAndQuery));
            }
        }
    }

    [Fact]
    public async Task FileUrlOfAnotherTenantUsesTheHostnameOfThatTenant()
    {
        var app = await TenancyWebApp.StartWithTenantsAsync("aa", "bb");
        await using var appLifetime = app.ConfigureAwait(true);

        Assert.Equal("aa.example.com,bb.example.com,localhost", await app.GetAsync(Hosts[0], "/file-hosts/bb"));
    }

    [Theory]
    [InlineData("/cookie", "aa")]
    [InlineData("/cookie/central", "from central work")]
    public async Task EncryptedCookieOpensOnlyInTheTenantOfItsRequest(string path, string value)
    {
        var app = await TenancyWebApp.StartWithTenantsAsync("aa", "bb");
        await using var appLifetime = app.ConfigureAwait(true);

        var answer = await app.SendAsync("GET", Hosts[0], path);

        Assert.Equal(200, answer.Status);
        var cookie = Assert.Single(answer.Response.Headers.GetValues("Set-Cookie")).Split(';')[0];
        Assert.Equal(value, await app.GetAsync(Hosts[0], "/cookie/value", ("Cookie", cookie)));
        Assert.Equal("none", await app.GetAsync(Hosts[1], "/cookie/value", ("Cookie", cookie)));
    }

    [Fact]
    public async Task ConcurrentRequestsKeepTheirTenant()
    {
        var app = await TenancyWebApp.StartWithTenantsAsync("aa", "bb");
        await using var appLifetime = app.ConfigureAwait(true);
        foreach (var host in Hosts)
            await app.SendAsync("POST", host, "/items/1/" + host[..2]);

        var answers = await Task.WhenAll(Enumerable.Range(0, 50).Select(async index =>
            (Host: Hosts[index % 2], Body: await app.GetAsync(Hosts[index % 2], "/busy").ConfigureAwait(false))));

        Assert.All(answers, answer => Assert.Equal(answer.Host[..2], answer.Body));
    }
}
