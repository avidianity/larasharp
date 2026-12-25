using Larasharp.Tests.Support.Tenancy;
using System.Globalization;
using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Feature.Tenancy;

/// <summary>Opens file links and calls webhooks of two tenants on the host that both share.</summary>
public sealed class SharedHostTests
{
    private const string Shared = "api.example.com";

    [Fact]
    public Task FileLinkOpensOnlyTheFileOfItsTenant() => RunAsync(async app =>
    {
        var signed = await PutAsync(app, "aa", "disk").ConfigureAwait(true);
        var other = await PutAsync(app, "bb", "disk").ConfigureAwait(true);
        var open = await PutAsync(app, "aa", "public").ConfigureAwait(true);

        Assert.Equal("file of aa", await app.GetAsync(Shared, signed).ConfigureAwait(true));
        Assert.Equal("file of bb", await app.GetAsync(Shared, other).ConfigureAwait(true));
        Assert.Equal("file of aa", await app.GetAsync(Shared, open).ConfigureAwait(true));

        // Both tenants have the file, so only the signature keeps the link of one away from the other.
        Assert.Equal("404", await app.GetAsync(Shared, signed.Replace(ScopeOf(signed), ScopeOf(other), StringComparison.Ordinal)).ConfigureAwait(true));
        Assert.Equal("404", await app.GetAsync(Shared, signed.Split('?')[0]).ConfigureAwait(true));
        Assert.Equal("400", await app.GetAsync(Shared, "/files/disk.txt").ConfigureAwait(true));
        Assert.Equal("404", await app.GetAsync("unknown.example.com", signed).ConfigureAwait(true));
        Assert.Equal("400", await app.GetAsync(Shared, signed, ("X-Tenant", "bb")).ConfigureAwait(true));
    });

    [Fact]
    public Task LinksOfARequestOnTheSharedHostStayThere() => RunAsync(static async app =>
        Assert.Equal(
            "api.example.com,api.example.com,localhost",
            await app.GetAsync(Shared, "/file-hosts/bb", ("X-Tenant", "aa")).ConfigureAwait(true)));

    [Fact]
    public Task KeyInTheAddressSelectsTheTenantOfAWebhook() => RunAsync(static async app =>
    {
        var webhook = await TenantKeyOutput.CreateAsync(app.Workspace, "aa", "webhook").ConfigureAwait(true);
        var websocket = await TenantKeyOutput.CreateAsync(app.Workspace, "aa", "websocket").ConfigureAwait(true);

        Assert.Equal("aa", await CallAsync(app, Shared, webhook).ConfigureAwait(true));
        Assert.Equal("404", await CallAsync(app, Shared, websocket).ConfigureAwait(true));
        Assert.Equal("404", await CallAsync(app, Shared, webhook[..^1] + (webhook[^1] == '0' ? '1' : '0')).ConfigureAwait(true));
        Assert.Equal("400", await CallAsync(app, Shared, "acme").ConfigureAwait(true));
        Assert.Equal("400", await CallAsync(app, Shared, webhook, ("X-Tenant", "bb")).ConfigureAwait(true));

        // On every other host the key is only a part of the path.
        Assert.Equal("bb", await CallAsync(app, "bb.example.com", webhook).ConfigureAwait(true));
        Assert.Equal("404", await CallAsync(app, "unknown.example.com", webhook).ConfigureAwait(true));

        await app.Workspace.RunAsync("tenant:key", "aa", "--remove=" + webhook).ConfigureAwait(true);
        Assert.Equal("404", await CallAsync(app, Shared, webhook).ConfigureAwait(true));
    });

    /// <summary>The sender of a wrong address must not reach another tenant because of a header or a page.</summary>
    [Fact]
    public Task AddressThatFindsNoTenantIsRefusedWhateverElseNamesOne() => RunAsync(static async app =>
    {
        var signed = await PutAsync(app, "aa", "disk").ConfigureAwait(true);
        var webhook = await TenantKeyOutput.CreateAsync(app.Workspace, "aa", "webhook").ConfigureAwait(true);
        var websocket = await TenantKeyOutput.CreateAsync(app.Workspace, "aa", "websocket").ConfigureAwait(true);
        var removed = await TenantKeyOutput.CreateAsync(app.Workspace, "bb", "webhook").ConfigureAwait(true);
        await app.Workspace.RunAsync("tenant:key", "bb", "--remove=" + removed).ConfigureAwait(true);

        foreach (var source in ((string, string)[])[("X-Tenant", "aa"), ("X-Tenant", "bb"), ("Origin", "https://bb.example.com")])
        {
            foreach (var key in (string[])[websocket, removed, "tk_" + new string('0', 40)])
                Assert.Equal("404", await CallAsync(app, Shared, key, source).ConfigureAwait(true));
            Assert.Equal("404", await app.GetAsync(Shared, $"/{webhook}/{webhook}", source).ConfigureAwait(true));
            Assert.Equal("404", await app.GetAsync(Shared, signed + "0", source).ConfigureAwait(true));
            Assert.Equal("404", await app.GetAsync(Shared, signed.Replace(ScopeOf(signed), "x", StringComparison.Ordinal), source).ConfigureAwait(true));
        }

        // A path that only resembles a key belongs to the application.
        foreach (var path in (string[])["tk_orders", "x" + webhook, webhook.ToUpperInvariant()])
            Assert.Equal("bb", await CallAsync(app, Shared, path, ("X-Tenant", "bb")).ConfigureAwait(true));
    });

    [Fact]
    public Task TenantsThatDoNotWorkAnswerAsOnTheirOwnHostname()
    {
        var gate = new TenantGateModule();
        return RunAsync(async app =>
        {
            await gate.OpenAsync(app.Web.Services, "aa").ConfigureAwait(true);
            var key = await TenantKeyOutput.CreateAsync(app.Workspace, "aa", "webhook").ConfigureAwait(true);
            var link = await PutAsync(app, "aa", "disk").ConfigureAwait(true);

            await gate.HoldAsync(app.Web.Services, "aa").ConfigureAwait(true);
            await ExpectAsync("503", "503").ConfigureAwait(true);
            await gate.OpenAsync(app.Web.Services, "aa").ConfigureAwait(true);
            await ExpectAsync("aa", "file of aa").ConfigureAwait(true);
            await app.Workspace.RunAsync("tenant:pause", "aa").ConfigureAwait(true);
            await ExpectAsync("503", "503").ConfigureAwait(true);
            await app.Workspace.RunAsync("tenant:close", "aa").ConfigureAwait(true);
            await ExpectAsync("404", "404").ConfigureAwait(true);

            async Task ExpectAsync(string webhook, string file)
            {
                Assert.Equal(webhook, await CallAsync(app, Shared, key).ConfigureAwait(true));
                Assert.Equal(file, await app.GetAsync(Shared, link).ConfigureAwait(true));
            }
        }, gate);
    }

    [Fact]
    public Task NothingChangesWithoutASharedHost() => RunAsync(
        static async app =>
        {
            var key = await TenantKeyOutput.CreateAsync(app.Workspace, "aa", "webhook").ConfigureAwait(true);
            var answer = await app.SendAsync("PUT", "aa.example.com", "/disk/disk.txt").ConfigureAwait(true);
            using var response = answer.Response;
            var link = new Uri(JsonSerializer.Deserialize<string>(answer.Body)!);

            Assert.Equal("aa.example.com", link.Host);
            Assert.Equal("404", await app.GetAsync(Shared, link.PathAndQuery).ConfigureAwait(true));
            Assert.Equal("404", await CallAsync(app, Shared, key).ConfigureAwait(true));
        },
        sharedHosts: "");

    private static async Task RunAsync(Func<TenancyWebApp, Task> test, TenantGateModule? gate = null, string sharedHosts = Shared)
    {
        var app = await TenancyWebApp.StartWithTenantsAsync(
            $"TENANCY_SHARED_HOSTS={sharedHosts}\nTENANCY_HEADER=X-Tenant",
            gate is null ? [] : [gate],
            "aa", "bb").ConfigureAwait(true);
        await using var lifetime = app.ConfigureAwait(true);
        await test(app).ConfigureAwait(true);
    }

    /// <summary>Returns the tenant that receives a webhook, or the status of a refusal.</summary>
    private static async Task<string> CallAsync(TenancyWebApp app, string host, string key, params (string Name, string Value)[] headers)
    {
        var (status, body, response) = await app.SendAsync("POST", host, "/webhooks/" + key, headers).ConfigureAwait(false);
        response.Dispose();
        return status == 200 ? body.Trim('"').Split(':')[0] : status.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Stores a file through the hostname of the tenant, and returns the path of its link.</summary>
    private static async Task<string> PutAsync(TenancyWebApp app, string code, string kind)
    {
        var answer = await app.SendAsync("PUT", code + ".example.com", $"/{kind}/{kind}.txt").ConfigureAwait(false);
        using var response = answer.Response;
        return new Uri(JsonSerializer.Deserialize<string>(answer.Body)!).PathAndQuery;
    }

    private static string ScopeOf(string link) => link.Split('/')[3];
}
