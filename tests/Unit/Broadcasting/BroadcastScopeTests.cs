using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Larasharp.Tests.Support.Broadcasting;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Http;
using System.Net.WebSockets;
using Xunit;

namespace Larasharp.Tests.Unit.Broadcasting;

public sealed class BroadcastScopeTests
{
    private static readonly string?[] Scopes = ["aa", "bb", null];
    private static readonly string[] SignedChannels = ["private-orders", "private-encrypted-orders", "presence-orders"];

    [Fact]
    public async Task AuthorizationWorksOnlyInItsScope()
    {
        var hub = new ScopedHub();
        await using var lifetime = hub.ConfigureAwait(true);
        List<string> leaks = [];
        foreach (var target in Scopes)
            leaks.AddRange(await FindAcceptedAsync(hub, target));

        Assert.Equal([.. Scopes.SelectMany(static scope => SignedChannels.Select(channel => $"{channel} of {scope} in {scope}"))], leaks);
    }

    [Fact]
    public async Task EncryptedChannelHasOneKeyForEachScope()
    {
        var hub = new ScopedHub();
        await using var lifetime = hub.ConfigureAwait(true);
        List<string?> keys = [];
        foreach (var scope in Scopes)
            keys.Add((await hub.AuthorizeAsync(scope, "private-encrypted-orders", "1.1")).SharedSecret);

        Assert.Equal(Scopes.Length, keys.Distinct(StringComparer.Ordinal).Count());
        var plain = BroadcastSigning.Authorize(
            "app-key", new("app-secret"), "private-encrypted-orders", "1.1", channelData: null, new(Convert.ToBase64String(new byte[32])));
        Assert.Equal(plain.SharedSecret, keys[^1]);
    }

    [Fact]
    public async Task EventReachesOnlySocketsOfItsScopeOnEveryServer()
    {
        var backplane = new FaultyBackplane();
        var first = new ScopedHub(backplane);
        await using var firstLifetime = first.ConfigureAwait(true);
        var second = new ScopedHub(backplane);
        await using var secondLifetime = second.ConfigureAwait(true);
        List<(string? Scope, BroadcastTestWebSocket Socket)> sockets = [];
        foreach (var (hub, scope) in new[] { first, second }.SelectMany(_ => Scopes, static (hub, scope) => (hub, scope)))
        {
            var (socket, _) = await hub.ConnectAsync(scope);
            Assert.True(await ScopedHub.SubscribeAsync(socket, "orders"));
            sockets.Add((scope, socket));
        }

        foreach (var scope in Scopes)
            await first.BroadcastAsync(scope, "orders", "of-" + (scope ?? "central"));

        await ScopedHub.WaitAsync(() => sockets.TrueForAll(static entry => ScopedHub.FramesOf(entry.Socket, "orders").Count() >= 2));
        Assert.All(sockets, static entry => Assert.Equal(
            ["pusher_internal:subscription_succeeded", "of-" + (entry.Scope ?? "central")], ScopedHub.FramesOf(entry.Socket, "orders")));
        Assert.Contains(backplane.Published, static message => message.Channels.SequenceEqual(["orders"]));
    }

    [Fact]
    public async Task SocketClosesWhenItsScopeEndsOrStops()
    {
        var states = new SettableStates();
        var clock = new ManualTime();
        var hub = new ScopedHub(states: states, clock: clock);
        await using var lifetime = hub.ConfigureAwait(true);
        var central = await hub.ConnectAsync(null);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(0, states.Reads);
        var paused = await hub.ConnectAsync("aa");
        var closed = await hub.ConnectAsync("bb");
        var open = await hub.ConnectAsync("cc");
        states.States["aa"] = ScopeState.Suspended;
        states.States["bb"] = ScopeState.Ended;

        states.Fails = true;
        await CheckAsync(clock, states);
        Assert.All([paused, closed, open], static client => Assert.Equal(WebSocketState.Open, client.Socket.State));

        states.Fails = false;
        await CheckAsync(clock, states);
        await ScopedHub.WaitAsync(() => paused.Socket.LastCloseStatus is not null && closed.Socket.LastCloseStatus is not null);
        Assert.Equal(4101, (int)paused.Socket.LastCloseStatus!);
        Assert.Contains("\"code\":4101", paused.Socket.SentFrames[^1].Replace("\\u0022", "\"", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Equal(4003, (int)closed.Socket.LastCloseStatus!);
        Assert.All([open, central], static client => Assert.Null(client.Socket.LastCloseStatus));
    }

    [Theory]
    [InlineData("pusher")]
    [InlineData("reverb")]
    public async Task HostedServiceRefusesWorkInsideScope(string name)
    {
        var scope = new SettableScope { Current = "aa" };
        using var http = new HttpClient();
        var driver = new PusherBroadcastDriver(
            http, new PusherBroadcastOptions("1", "key", new("secret"), "service.example.com"), TimeProvider.System, name, encryptionMasterKey: null, scope);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => driver.BroadcastAsync(["orders"], "saved", new Dictionary<string, object?>(), cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains(name, error.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => driver.AuthorizeAsync("private-orders", "1.1", cancellationToken: TestContext.Current.CancellationToken));

        scope.Current = null;
        Assert.StartsWith("key:", (await driver.AuthorizeAsync("private-orders", "1.1", cancellationToken: TestContext.Current.CancellationToken)).Auth, StringComparison.Ordinal);
    }

    /// <summary>Tries the authorizations of every scope on a socket of one scope, and names the accepted ones.</summary>
    private static async Task<List<string>> FindAcceptedAsync(ScopedHub hub, string? target)
    {
        var (socket, id) = await hub.ConnectAsync(target).ConfigureAwait(true);
        List<string> accepted = [];
        foreach (var (channel, issuer) in SignedChannels.SelectMany(channel => Scopes.OrderBy(issuer => issuer == target), static (channel, issuer) => (channel, issuer)))
        {
            var member = Channel.IsPresence(channel) ? new { user_id = "7" } : null;
            var authorization = await hub.AuthorizeAsync(issuer, channel, id, member).ConfigureAwait(true);
            if (await ScopedHub.SubscribeAsync(socket, channel, authorization).ConfigureAwait(true))
                accepted.Add($"{channel} of {issuer} in {target}");
        }

        return accepted;
    }

    /// <summary>Moves the clock until the server reads the states again.</summary>
    private static Task CheckAsync(ManualTime clock, SettableStates states)
    {
        var before = states.Reads;
        return ScopedHub.WaitAsync(() =>
        {
            clock.Advance(states.CheckInterval);
            return states.Reads > before;
        });
    }
}
