using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Drivers;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Core;
using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Support.Broadcasting;

/// <summary>A WebSocket server whose test sets the isolation scope of each connection, authorization and broadcast.</summary>
internal sealed class ScopedHub : IAsyncDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private static readonly WebSocketBroadcastOptions Options = new() { Key = "app-key", Secret = new("app-secret"), ActivityTimeout = TimeSpan.Zero };
    private static readonly Secret MasterKey = new(Convert.ToBase64String(new byte[32]));
    private readonly SettableScope scope = new();
    private readonly BroadcastWebSocketHub hub;
    private readonly List<(BroadcastTestWebSocket Socket, Task Session)> sessions = [];

    internal ScopedHub(FaultyBackplane? backplane = null, IScopeStates? states = null, TimeProvider? clock = null)
    {
        hub = new BroadcastWebSocketHub(Options, backplane, clock, logger: null, maxSnapshotPartBytes: 65_536, isolationScope: scope, scopeStates: states);
        Driver = new WebSocketBroadcastDriver(hub, Options, MasterKey, scope);
    }

    internal WebSocketBroadcastDriver Driver { get; }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal async Task<(BroadcastTestWebSocket Socket, string Id)> ConnectAsync(string? inScope)
    {
        scope.Current = inScope;
        var (socket, id, _) = BroadcastPresenceTestSupport.CreateObservingSocket(completeIncomingOnCloseOutput: true);
        sessions.Add((socket, BroadcastPresenceTestSupport.RunAndDisposeWebSocketAsync(hub, socket, Token)));
        return (socket, await id.Task.WaitAsync(Limit, Token).ConfigureAwait(false));
    }

    internal Task<BroadcastAuthResult> AuthorizeAsync(string? inScope, string channel, string socketId, object? member = null)
    {
        scope.Current = inScope;
        return Driver.AuthorizeAsync(channel, socketId, member, Token);
    }

    /// <summary>Subscribes with an authorization of the given scope, and waits for the answer.</summary>
    internal static async Task<bool> SubscribeAsync(BroadcastTestWebSocket socket, string channel, BroadcastAuthResult? authorization = null)
    {
        var answered = socket.SentFrames.Count;
        var data = new Dictionary<string, string?> { ["channel"] = channel };
        if (authorization is not null)
            data["auth"] = authorization.Auth;
        if (authorization?.ChannelData is { } member)
            data["channel_data"] = member;
        socket.EnqueueIncoming(JsonSerializer.Serialize(new { @event = "pusher:subscribe", data }));
        await WaitAsync(() => FramesOf(socket, channel, answered).Any(static name => name.Contains("subscription", StringComparison.Ordinal))).ConfigureAwait(false);
        return FramesOf(socket, channel, answered).Contains("pusher_internal:subscription_succeeded");
    }

    internal Task BroadcastAsync(string? inScope, string channel, string eventName)
    {
        scope.Current = inScope;
        return Driver.BroadcastAsync(BroadcastMessage.Prepare([channel], eventName, new Dictionary<string, object?>(), new BroadcastEncrypter(MasterKey, scope)), Token);
    }

    internal static Task WaitAsync(Func<bool> condition) => BroadcastPresenceTestSupport.WaitUntilAsync(condition, Limit, Token);

    /// <summary>Gets the names of the events that a socket received on a channel.</summary>
    internal static IEnumerable<string> FramesOf(BroadcastTestWebSocket socket, string channel, int skip = 0) =>
        socket.SentFrames.Skip(skip).Select(static frame => JsonElement.Parse(frame))
            .Where(frame => frame.TryGetProperty("channel", out var name) && name.GetString() == channel)
            .Select(static frame => frame.GetProperty("event").GetString()!);

    public async ValueTask DisposeAsync()
    {
        foreach (var (socket, _) in sessions)
            socket.AbortWithWebSocketException();
        await Task.WhenAll(sessions.Select(static session => session.Session)).ConfigureAwait(false);
        await hub.DisposeAsync().ConfigureAwait(false);
    }
}
