using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Tests.Support.Broadcasting;
using Larasharp.Tests.Support.Tenancy;
using System.Net.WebSockets;
using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Feature.Tenancy;

/// <summary>Connects sockets with the public key of a tenant on the host that all tenants share.</summary>
public sealed class SharedHostSocketTests
{
    private const string Shared = "api.example.com";

    private static CancellationToken Token => TenancyWorkspace.Token;

    [Fact]
    public Task SocketKeepsItsTenantAfterItsKeyIsRemoved() => RunAsync(static async (app, workspace, _) =>
    {
        using var a = await SubscribeAsync(app, await TenantKeyOutput.CreateAsync(workspace, "aa", "websocket").ConfigureAwait(true)).ConfigureAwait(true);
        var key = await TenantKeyOutput.CreateAsync(workspace, "bb", "websocket").ConfigureAwait(true);
        using var b = await SubscribeAsync(app, key).ConfigureAwait(true);

        await workspace.RunAsync("tenant:key", "bb", "--remove=" + key).ConfigureAwait(true);

        await BroadcastAsync(app, "aa").ConfigureAwait(true);
        await BroadcastAsync(app, "bb").ConfigureAwait(true);
        Assert.Equal("aa", await ReadValueAsync(a).ConfigureAwait(true));
        Assert.Equal("bb", await ReadValueAsync(b).ConfigureAwait(true));
        Assert.Equal(4001, await CloseCodeAsync(app, Shared, key).ConfigureAwait(true));
    });

    [Fact]
    public Task KeyThatSelectsNoTenantClosesTheSocket() => RunAsync(static async (app, workspace, _) =>
    {
        var websocket = await TenantKeyOutput.CreateAsync(workspace, "aa", "websocket").ConfigureAwait(true);
        var webhook = await TenantKeyOutput.CreateAsync(workspace, "aa", "webhook").ConfigureAwait(true);

        foreach (var key in (string[])[webhook, "tk_" + new string('0', 40), "unknown", TenantBroadcastServer.AppKey])
            Assert.Equal(4001, await CloseCodeAsync(app, Shared, key).ConfigureAwait(true));

        // On the hostname of a tenant only the application key works, even for the key of the same tenant.
        Assert.Equal(4001, await CloseCodeAsync(app, "aa.example.com", websocket).ConfigureAwait(true));
        Assert.Equal(4003, await CloseCodeAsync(app, "unknown.example.com", websocket).ConfigureAwait(true));
    });

    [Fact]
    public Task TenantThatDoesNotWorkClosesTheSocketAsOnItsOwnHostname() => RunAsync(static async (app, workspace, gate) =>
    {
        await gate.OpenAsync(app.Web.Services, "aa").ConfigureAwait(true);
        var key = await TenantKeyOutput.CreateAsync(workspace, "aa", "websocket").ConfigureAwait(true);
        using var open = await SubscribeAsync(app, key).ConfigureAwait(true);

        await gate.HoldAsync(app.Web.Services, "aa").ConfigureAwait(true);
        Assert.Equal(4101, await ReadCloseCodeAsync(open).ConfigureAwait(true));
        Assert.Equal(4101, await CloseCodeAsync(app, Shared, key).ConfigureAwait(true));
        await gate.OpenAsync(app.Web.Services, "aa").ConfigureAwait(true);
        using var again = await SubscribeAsync(app, key).ConfigureAwait(true);
        await workspace.RunAsync("tenant:pause", "aa").ConfigureAwait(true);
        Assert.Equal(4101, await CloseCodeAsync(app, Shared, key).ConfigureAwait(true));
        await workspace.RunAsync("tenant:close", "aa").ConfigureAwait(true);
        Assert.Equal(4003, await CloseCodeAsync(app, Shared, key).ConfigureAwait(true));
    });

    /// <summary>The first use fills the cache of the server, which must not answer for the other purpose.</summary>
    [Fact]
    public Task RememberedKeyStillWorksForOnePurposeOnly() => RunAsync(
        static async (app, workspace, _) =>
        {
            var key = await TenantKeyOutput.CreateAsync(workspace, "aa", "websocket").ConfigureAwait(true);
            using var socket = await SubscribeAsync(app, key).ConfigureAwait(true);
            await workspace.RunAsync("tenant:key", "aa", "--remove=" + key).ConfigureAwait(true);
            using var remembered = await SubscribeAsync(app, key).ConfigureAwait(true);

            var (status, _, response) = await app.SendAsync("POST", Shared, "/webhooks/" + key).ConfigureAwait(true);

            response.Dispose();
            Assert.Equal(404, status);
        },
        "TENANCY_CACHE_SECONDS=600");

    /// <summary>The client chooses its headers, so only the route may decide what a key is for.</summary>
    [Fact]
    public Task UpgradeHeadersDoNotChangeThePurposeOfAKey() => RunAsync(static async (app, workspace, _) =>
    {
        (string, string)[] upgrade =
        [
            ("Connection", "Upgrade"), ("Upgrade", "websocket"), ("Sec-WebSocket-Version", "13"), ("Sec-WebSocket-Key", Convert.ToBase64String(new byte[16])),
        ];
        var websocket = await TenantKeyOutput.CreateAsync(workspace, "aa", "websocket").ConfigureAwait(true);
        var webhook = await TenantKeyOutput.CreateAsync(workspace, "aa", "webhook").ConfigureAwait(true);

        Assert.Equal("404", await app.GetAsync(Shared, "/cache/" + websocket, upgrade).ConfigureAwait(true));
        Assert.Equal("404", await app.GetAsync(Shared, "/unmapped/" + websocket, upgrade).ConfigureAwait(true));
        Assert.Equal("none", await app.GetAsync(Shared, "/cache/" + webhook, upgrade).ConfigureAwait(true));
        Assert.Equal("400", await app.GetAsync(Shared, "/app/" + websocket).ConfigureAwait(true));
        Assert.Equal("404", await app.GetAsync(Shared, "/app/" + webhook).ConfigureAwait(true));
    });

    [Fact]
    public Task SocketWhoseSourcesDisagreeCloses() => RunAsync(
        static async (app, workspace, _) =>
        {
            var key = await TenantKeyOutput.CreateAsync(workspace, "aa", "websocket").ConfigureAwait(true);

            Assert.Equal(4001, await CloseCodeAsync(app, Shared, key, ("Origin", "https://bb.example.com")).ConfigureAwait(true));
            Assert.Equal(4001, await CloseCodeAsync(app, Shared, key, ("X-Tenant", "bb")).ConfigureAwait(true));
            Assert.Equal(4001, await CloseCodeAsync(app, Shared, key, ("X-Tenant", "unknown")).ConfigureAwait(true));
            Assert.Equal(4001, await CloseCodeAsync(app, Shared, "tk_" + new string('0', 40), ("X-Tenant", "aa")).ConfigureAwait(true));
            Assert.Equal(4001, await CloseCodeAsync(app, "aa.example.com", TenantBroadcastServer.AppKey, ("X-Tenant", "bb")).ConfigureAwait(true));
        },
        "TENANCY_HEADER=X-Tenant");

    /// <summary>A client stops for good after code 4001, so a failure must refuse the handshake, which the client repeats.</summary>
    [Fact]
    public Task FailureOfTheCentralDatabaseLetsTheClientTryAgain() => RunAsync(static async (app, workspace, _) =>
    {
        var key = await TenantKeyOutput.CreateAsync(workspace, "aa", "websocket").ConfigureAwait(true);
        await RenameAsync(app, "tenant_keys", "hidden_keys").ConfigureAwait(true);

        var error = await Assert.ThrowsAsync<WebSocketException>(() => CloseCodeAsync(app, Shared, key)).ConfigureAwait(true);

        Assert.Contains("500", error.Message, StringComparison.Ordinal);
        await RenameAsync(app, "hidden_keys", "tenant_keys").ConfigureAwait(true);
        using var socket = await SubscribeAsync(app, key).ConfigureAwait(true);
    });

    private static async Task RunAsync(Func<TenancyWebApp, TenancyWorkspace, TenantGateModule, Task> test, string environment = "")
    {
        var workspace = await TenancyWorkspace.CreateAsync(
            environment: $"{TenantBroadcastServer.Environment}\nTENANCY_SHARED_HOSTS={Shared}\n{environment}").ConfigureAwait(true);
        await using var workspaceLifetime = workspace.ConfigureAwait(true);
        await workspace.CreateTenantsAsync("aa", "bb").ConfigureAwait(true);
        var gate = new TenantGateModule();
        var app = await TenantBroadcastServer.StartAsync(workspace, gate).ConfigureAwait(true);
        await using var appLifetime = app.ConfigureAwait(true);
        await test(app, workspace, gate).ConfigureAwait(true);
    }

    private static Task<int> RenameAsync(TenancyWebApp app, string table, string name) =>
        app.Web.Services.GetRequiredService<IDatabaseManager>().CentralConnection()
            .ExecuteAsync(SqlQuery.Raw($"alter table {table} rename to {name}"), Token);

    private static async Task BroadcastAsync(TenancyWebApp app, string code)
    {
        var (status, _, response) = await app.SendAsync("POST", code + ".example.com", "/broadcast/orders/" + code).ConfigureAwait(false);
        response.Dispose();
        Assert.Equal(200, status);
    }

    private static async Task<ClientWebSocket> SubscribeAsync(TenancyWebApp app, string key)
    {
        var socket = await ConnectAsync(app, Shared, key).ConfigureAwait(false);
        BroadcastTestHost.ReadSocketId(await BroadcastTestHost.ReceiveJsonAsync(socket, Token).ConfigureAwait(false));
        await BroadcastTestHost.SendJsonAsync(socket, new { @event = "pusher:subscribe", data = new { channel = "orders" } }, Token).ConfigureAwait(false);
        await BroadcastTestHost.ReceiveJsonAsync(socket, Token).ConfigureAwait(false);
        return socket;
    }

    private static async Task<string?> ReadValueAsync(ClientWebSocket socket)
    {
        var frame = await BroadcastTestHost.ReceiveJsonAsync(socket, Token).ConfigureAwait(false);
        using var data = JsonDocument.Parse(frame.GetProperty("data").GetString()!);
        return data.RootElement.GetProperty("value").GetString();
    }

    private static async Task<int> CloseCodeAsync(TenancyWebApp app, string host, string key, params (string Name, string Value)[] headers)
    {
        using var socket = await ConnectAsync(app, host, key, headers).ConfigureAwait(false);
        return await ReadCloseCodeAsync(socket).ConfigureAwait(false);
    }

    private static async Task<int> ReadCloseCodeAsync(ClientWebSocket socket)
    {
        var buffer = new byte[4096];
        while ((await socket.ReceiveAsync(buffer, Token).WaitAsync(TimeSpan.FromSeconds(30), Token).ConfigureAwait(false)).MessageType != WebSocketMessageType.Close)
        {
        }

        return (int)socket.CloseStatus!.Value;
    }

    private static async Task<ClientWebSocket> ConnectAsync(TenancyWebApp app, string host, string key, params (string Name, string Value)[] headers)
    {
        var socket = new ClientWebSocket();
        foreach (var (name, value) in headers.Append(("Host", host)))
            socket.Options.SetRequestHeader(name, value);
        await socket.ConnectAsync(BroadcastTestHost.GetServerEndpoints(app.Web, key).WebSocketUri, Token).ConfigureAwait(false);
        return socket;
    }
}
