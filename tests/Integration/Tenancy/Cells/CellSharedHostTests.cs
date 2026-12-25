using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.OAuth;
using Larasharp.Framework.OAuth.Tokens;
using Larasharp.Tests.Support.Broadcasting;
using Larasharp.Tests.Support.Tenancy;
using System.Net.WebSockets;
using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells;

/// <summary>Sends requests to a host that all tenants of all cells share. Each cell must answer only for its own tenants.</summary>
[Trait("Category", "Integration")]
public sealed class CellSharedHostTests
{
    private const string Shared = "api.example.com";
    private const string Header = "X-Customer";
    private const string TryAgain = "503 with Retry-After";

    [DatabaseFact]
    public Task EverySourceOfATenantWorksOnlyInItsCell() => RunAsync(async app =>
    {
        app.Set("OAUTH_PRIVATE_KEY", SigningKeys.Generate());
        app.Set("OAUTH_CONSENT_URL", "https://admin.example.com/consent");
        var first = await StartAsync(app, "cell-a", new OAuthServiceProvider()).ConfigureAwait(false);
        await using var firstLifetime = first.ConfigureAwait(false);
        var second = await StartAsync(app, "cell-b", new OAuthServiceProvider()).ConfigureAwait(false);
        await using var secondLifetime = second.ConfigureAwait(false);
        var ofA = await CreateSourcesAsync(app, first, "aa").ConfigureAwait(false);
        var ofB = await CreateSourcesAsync(app, second, "bb").ConfigureAwait(false);

        await AssertAsync(first, ofA, isServed: true).ConfigureAwait(false);
        await AssertAsync(first, ofB, isServed: false).ConfigureAwait(false);
        await AssertAsync(second, ofB, isServed: true).ConfigureAwait(false);
        await AssertAsync(second, ofA, isServed: false).ConfigureAwait(false);

        await app.HoldAsync("aa", "cell-b").ConfigureAwait(false);
        await BeatAsync(first, second).ConfigureAwait(false);
        await AssertAsync(first, ofA, isServed: false).ConfigureAwait(false);
        await AssertAsync(second, ofA, isServed: false).ConfigureAwait(false);

        // The links, keys and tokens of the first cell keep working in the cell that takes the tenant.
        await app.AssignAsync("aa", "cell-b").ConfigureAwait(false);
        await BeatAsync(first, second).ConfigureAwait(false);
        await AssertAsync(first, ofA, isServed: false).ConfigureAwait(false);
        await AssertAsync(second, ofA, isServed: true).ConfigureAwait(false);
    });

    [DatabaseFact]
    public Task SocketKeyWorksOnlyInTheCellOfItsTenant() => RunAsync(async app =>
    {
        foreach (var line in TenantBroadcastServer.Environment.Split('\n'))
            app.Set(line.Split('=', 2)[0], line.Split('=', 2)[1]);
        var own = await TenantKeyOutput.CreateAsync(app.Workspace, "aa", "websocket").ConfigureAwait(false);
        var other = await TenantKeyOutput.CreateAsync(app.Workspace, "bb", "websocket").ConfigureAwait(false);
        var web = await TenantBroadcastServer.StartAsync(app.Workspace).ConfigureAwait(false);
        await using var lifetime = web.ConfigureAwait(false);

        using var open = await ConnectAsync(web, own).ConfigureAwait(false);
        BroadcastTestHost.ReadSocketId(await BroadcastTestHost.ReceiveJsonAsync(open, CellApp.Token).ConfigureAwait(false));
        using var refused = await ConnectAsync(web, other).ConfigureAwait(false);
        await AssertTryAgainAsync(refused).ConfigureAwait(false);

        await app.AssignAsync("aa", "cell-b").ConfigureAwait(false);
        await CellApp.BeatAsync(web.Web.Services).ConfigureAwait(false);
        await AssertTryAgainAsync(open).ConfigureAwait(false);
        using var late = await ConnectAsync(web, own).ConfigureAwait(false);
        await AssertTryAgainAsync(late).ConfigureAwait(false);
    });

    /// <summary>No cell knows whether such a token was revoked, so it must not even choose a tenant.</summary>
    [DatabaseFact]
    public Task TokenFromBeforeTheCellsNamesNoTenant() => RunAsync(async app =>
    {
        app.Set("APP_INSTANCE", string.Empty);
        await app.ExecuteAsync("update framework.tenants set cell_id = null; delete from framework.cells").ConfigureAwait(false);
        string old;
        var before = await TenancyWebApp.StartAsync(app.Workspace, controllers: [typeof(TenantCredentialsController)]).ConfigureAwait(false);
        await using (before.ConfigureAwait(false))
        {
            old = "Bearer " + await before.GetAsync("aa.example.com", "/credentials/access").ConfigureAwait(false);
            Assert.Equal("aa:aa", await before.GetAsync(Shared, "/tenant", ("Authorization", old)).ConfigureAwait(false));
        }

        await app.AddCellAsync("cell-a").ConfigureAwait(false);
        await app.AssignAsync("aa", "cell-a").ConfigureAwait(false);
        var cell = await StartAsync(app, "cell-a").ConfigureAwait(false);
        await using var lifetime = cell.ConfigureAwait(false);
        Assert.Equal("401", await cell.GetAsync(Shared, "/tenant", ("Authorization", old)).ConfigureAwait(false));
    });

    private static Task RunAsync(Func<CellApp, Task> test) => CellApp.RunInCellAsync(async app =>
    {
        app.UseRedisCache();
        app.Set("TENANCY_SHARED_HOSTS", Shared);
        app.Set("TENANCY_HEADER", Header);
        await test(app).ConfigureAwait(false);
    });

    private static Task<TenancyWebApp> StartAsync(CellApp app, string cell, params IServiceProviderModule[] modules)
    {
        app.Set("APP_INSTANCE", cell);
        return TenancyWebApp.StartAsync(app.Workspace, controllers: [typeof(TenantCredentialsController)], modules: modules);
    }

    /// <summary>Lets the cell of a tenant create everything that can name this tenant on the shared host.</summary>
    private static async Task<Source[]> CreateSourcesAsync(CellApp app, TenancyWebApp web, string code)
    {
        var host = code + ".example.com";
        var jwt = await web.GetAsync(host, "/credentials/access").ConfigureAwait(false);
        var oauth = string.Empty;
        await TenancyWorkspace.InTenantAsync(web.Web.Services, code, services =>
        {
            oauth = services.GetRequiredService<AccessTokenIssuer>().Issue(new Grant("grant", "client", "7", [], "https://api.example.com", IsRefreshable: false), []);
            return Task.CompletedTask;
        }).ConfigureAwait(false);
        var key = await TenantKeyOutput.CreateAsync(app.Workspace, code, "webhook").ConfigureAwait(false);
        var name = $"{code}:{code}";
        var file = "file of " + code;
        return
        [
            new("GET", "/tenant", name, ("Authorization", "Bearer " + jwt)),
            new("GET", "/tenant", name, ("Authorization", "Bearer " + oauth)),
            new("GET", "/tenant", name, ("Origin", "https://" + host)),
            new("GET", "/tenant", name, (Header, code)),
            new("GET", await PutAsync("/disk/signed.txt").ConfigureAwait(false), file),
            new("GET", await PutAsync("/public/open.txt").ConfigureAwait(false), file),
            new("POST", "/webhooks/" + key, $"{code}:{key.Length}"),
        ];

        async Task<string> PutAsync(string path)
        {
            var (status, body, response) = await web.SendAsync("PUT", host, path).ConfigureAwait(false);
            response.Dispose();
            Assert.True(status == 200, body);
            return JsonSerializer.Deserialize<Uri>(body)!.PathAndQuery;
        }
    }

    private static async Task AssertAsync(TenancyWebApp web, Source[] sources, bool isServed)
    {
        foreach (var source in sources)
        {
            var (status, body, response) = await web.SendAsync(source.Method, Shared, source.Path, source.Headers).ConfigureAwait(false);
            using (response)
            {
                var answer = status == 200 ? body.Trim('"') : $"{status}{(response.Headers.RetryAfter is null ? string.Empty : " with Retry-After")}";
                Assert.Equal((source, isServed ? source.Answer : TryAgain), (source, answer));
            }
        }
    }

    private static async Task BeatAsync(params TenancyWebApp[] cells)
    {
        foreach (var cell in cells)
            await CellApp.BeatAsync(cell.Web.Services).ConfigureAwait(false);
    }

    private static async Task<ClientWebSocket> ConnectAsync(TenancyWebApp web, string key)
    {
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Host", Shared);
        await socket.ConnectAsync(BroadcastTestHost.GetServerEndpoints(web.Web, key).WebSocketUri, CellApp.Token).ConfigureAwait(false);
        return socket;
    }

    /// <summary>The official client connects again after code 4101, and then the router can know the new cell.</summary>
    private static async Task AssertTryAgainAsync(ClientWebSocket socket)
    {
        await BroadcastTestHost.ReceiveCloseAsync(socket, CellApp.Token).ConfigureAwait(false);
        Assert.Equal(4101, (int)socket.CloseStatus!.Value);
    }

    private sealed record Source(string Method, string Path, string Answer, params (string Name, string Value)[] Headers);
}
