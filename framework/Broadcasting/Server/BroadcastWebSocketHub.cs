using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Configuration;

namespace Larasharp.Framework.Broadcasting.Server;

/// <summary>Built-in Pusher-protocol WebSocket server hub with channel subscriptions, presence tracking, whispers, and optional backplane fan-out.</summary>
public sealed class BroadcastWebSocketHub : IAsyncDisposable
{
    private readonly WebSocketBroadcastOptions options;
    private readonly IBroadcastBackplane? backplane;
    private readonly string nodeId = Guid.NewGuid().ToString("N");
    private readonly ConcurrentDictionary<string, BroadcastClientConnection> clients = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> subscriptions = new(StringComparer.Ordinal);
    private IAsyncDisposable? backplaneSubscription;

    public BroadcastWebSocketHub(WebSocketBroadcastOptions options, IBroadcastBackplane? backplane = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        this.options = options;
        this.backplane = backplane;
    }

    /// <summary>Gets the number of currently connected WebSocket clients.</summary>
    public int ConnectedCount => clients.Count;

    /// <summary>Subscribes to the configured <see cref="IBroadcastBackplane"/>, if any.</summary>
    public async Task StartBackplaneAsync(CancellationToken cancellationToken = default)
    {
        if (backplane is null || backplaneSubscription is not null)
            return;
        backplaneSubscription = await backplane.SubscribeAsync(OnBackplaneMessageAsync, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Handles an accepted WebSocket connection speaking the Pusher wire protocol.</summary>
    public async Task HandleConnectionAsync(WebSocket socket, string appKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (!string.Equals(appKey, options.Key, StringComparison.Ordinal))
        {
            await SendAndCloseAsync(socket, BroadcastProtocol.Error("Application key does not exist.", 4001),
                WebSocketCloseStatus.PolicyViolation, "Invalid application key", cancellationToken).ConfigureAwait(false);
            return;
        }

        var socketId = GenerateSocketId();
        using var client = new BroadcastClientConnection(socketId, socket);
        clients[socketId] = client;
        BroadcastingTelemetry.ConnectionOpened();
        try
        {
            var timeout = Math.Max(1, (int)options.ActivityTimeout.TotalSeconds);
            await client.SendTextAsync(BroadcastProtocol.ConnectionEstablished(socketId, timeout), cancellationToken).ConfigureAwait(false);
            await ReceiveLoopAsync(client, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            clients.TryRemove(socketId, out _);
            BroadcastingTelemetry.ConnectionClosed();
            await CleanupClientAsync(client).ConfigureAwait(false);
        }
    }

    /// <summary>Delivers an event to subscribed local clients and publishes to peer nodes through the backplane.</summary>
    public async Task BroadcastAsync(
        IReadOnlyList<string> channels,
        string eventName,
        string dataJson,
        string? socketId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(channels);
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);
        ArgumentNullException.ThrowIfNull(dataJson);

        await DeliverLocalAsync(channels, eventName, dataJson, socketId, cancellationToken).ConfigureAwait(false);
        if (backplane is not null)
        {
            var envelope = new BroadcastBackplaneMessage(nodeId, [.. channels], eventName, dataJson, socketId);
            await backplane.PublishAsync(envelope, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (backplaneSubscription is not null)
        {
            await backplaneSubscription.DisposeAsync().ConfigureAwait(false);
            backplaneSubscription = null;
        }
    }

    private Task OnBackplaneMessageAsync(BroadcastBackplaneMessage message)
    {
        if (string.Equals(message.OriginNodeId, nodeId, StringComparison.Ordinal))
            return Task.CompletedTask;
        return DeliverLocalAsync(message.Channels, message.EventName, message.DataJson, message.SocketId, CancellationToken.None);
    }

    private async Task ReceiveLoopAsync(BroadcastClientConnection client, CancellationToken cancellationToken)
    {
        var buffer = new byte[Math.Min(options.MaxMessageBytes, 8192)];
        using var stream = new MemoryStream();

        while (client.Socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
        {
            stream.SetLength(0);
            WebSocketReceiveResult result;
            do
            {
                result = await client.Socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await CloseQuietlyAsync(client.Socket, WebSocketCloseStatus.NormalClosure, "Closed", cancellationToken).ConfigureAwait(false);
                    return;
                }
                if (stream.Length + result.Count > options.MaxMessageBytes)
                {
                    await SendAndCloseAsync(client.Socket, BroadcastProtocol.Error("Payload exceeds maximum allowed size.", 4301),
                        WebSocketCloseStatus.MessageTooBig, "Message too big", cancellationToken).ConfigureAwait(false);
                    return;
                }
                await stream.WriteAsync(buffer.AsMemory(0, result.Count), cancellationToken).ConfigureAwait(false);
            }
            while (!result.EndOfMessage);

            if (result.MessageType != WebSocketMessageType.Text)
                continue;

            var text = Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
            await HandleMessageAsync(client, text, cancellationToken).ConfigureAwait(false);
        }
    }

    private Task HandleMessageAsync(BroadcastClientConnection client, string text, CancellationToken cancellationToken)
    {
        if (!BroadcastProtocol.TryParseFrame(text, out var eventName, out var channel, out var data, out var rawData))
            return client.SendTextAsync(BroadcastProtocol.Error("Invalid protocol message.", 4200), cancellationToken);

        return eventName switch
        {
            "pusher:ping" => client.SendTextAsync(BroadcastProtocol.Pong(), cancellationToken),
            "pusher:subscribe" => HandleSubscribeAsync(client, data, cancellationToken),
            "pusher:unsubscribe" => HandleUnsubscribeAsync(client, data, cancellationToken),
            _ when eventName.StartsWith("client-", StringComparison.Ordinal) =>
                HandleWhisperAsync(client, channel, eventName, rawData, cancellationToken),
            _ => Task.CompletedTask,
        };
    }

    private async Task HandleSubscribeAsync(BroadcastClientConnection client, JsonElement data, CancellationToken cancellationToken)
    {
        if (!BroadcastProtocol.TryParseSubscribe(data, out var channelName, out var auth, out var channelData))
        {
            await client.SendTextAsync(BroadcastProtocol.Error("Invalid subscribe payload.", 4200), cancellationToken).ConfigureAwait(false);
            return;
        }

        PresenceMember? member = null;
        if (Channel.RequiresAuthorization(channelName))
        {
            if (!BroadcastSigning.VerifyChannelAuth(options.Key, options.Secret, channelName, client.SocketId, auth, channelData))
            {
                await client.SendTextAsync(BroadcastProtocol.Error("Subscription authorization failed.", 4009), cancellationToken).ConfigureAwait(false);
                return;
            }
            if (Channel.IsPresence(channelName) && !BroadcastProtocol.TryParsePresenceMember(channelData, out member))
            {
                await client.SendTextAsync(BroadcastProtocol.Error("Invalid presence channel_data.", 4009), cancellationToken).ConfigureAwait(false);
                return;
            }
        }

        var isNewPresenceUser = member is not null && !HasPresenceUser(channelName, member.UserId);
        client.Channels[channelName] = member;
        subscriptions.GetOrAdd(channelName, static _ => new ConcurrentDictionary<string, byte>(StringComparer.Ordinal))[client.SocketId] = 0;

        if (Channel.IsPresence(channelName))
        {
            var members = CollectPresenceMembers(channelName);
            await client.SendTextAsync(BroadcastProtocol.SubscriptionSucceeded(channelName, members), cancellationToken).ConfigureAwait(false);
            if (isNewPresenceUser && member is not null)
                await SendToChannelAsync(channelName, BroadcastProtocol.MemberAdded(channelName, member), client.SocketId, cancellationToken).ConfigureAwait(false);
            return;
        }

        await client.SendTextAsync(BroadcastProtocol.SubscriptionSucceeded(channelName), cancellationToken).ConfigureAwait(false);
    }

    private async Task HandleUnsubscribeAsync(BroadcastClientConnection client, JsonElement data, CancellationToken cancellationToken)
    {
        if (!BroadcastProtocol.TryParseSubscribe(data, out var channelName, out _, out _))
            return;
        await UnsubscribeChannelAsync(client, channelName, cancellationToken).ConfigureAwait(false);
    }

    private async Task HandleWhisperAsync(
        BroadcastClientConnection client,
        string? channelName,
        string eventName,
        string rawData,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(channelName) || !Channel.RequiresAuthorization(channelName) || !client.Channels.ContainsKey(channelName))
        {
            await client.SendTextAsync(BroadcastProtocol.Error("Client events require an authorized private or presence subscription.", 4009), cancellationToken).ConfigureAwait(false);
            return;
        }

        await BroadcastAsync([channelName], eventName, rawData, client.SocketId, cancellationToken).ConfigureAwait(false);
    }

    private async Task CleanupClientAsync(BroadcastClientConnection client)
    {
        foreach (var channelName in client.Channels.Keys.ToArray())
            await UnsubscribeChannelAsync(client, channelName, CancellationToken.None).ConfigureAwait(false);
    }

    private async Task UnsubscribeChannelAsync(BroadcastClientConnection client, string channelName, CancellationToken cancellationToken)
    {
        if (!client.Channels.TryRemove(channelName, out var member))
            return;
        if (subscriptions.TryGetValue(channelName, out var members))
        {
            members.TryRemove(client.SocketId, out _);
            if (members.IsEmpty)
                subscriptions.TryRemove(channelName, out _);
        }

        if (member is not null && !HasPresenceUser(channelName, member.UserId))
            await SendToChannelAsync(channelName, BroadcastProtocol.MemberRemoved(channelName, member.UserId), client.SocketId, cancellationToken).ConfigureAwait(false);
    }

    private async Task DeliverLocalAsync(
        IReadOnlyList<string> channels,
        string eventName,
        string dataJson,
        string? excludeSocketId,
        CancellationToken cancellationToken)
    {
        foreach (var channelName in channels)
        {
            var frame = BroadcastProtocol.ChannelEvent(channelName, eventName, dataJson);
            await SendToChannelAsync(channelName, frame, excludeSocketId, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task SendToChannelAsync(string channelName, string frame, string? excludeSocketId, CancellationToken cancellationToken)
    {
        if (!subscriptions.TryGetValue(channelName, out var subscriberIds))
            return;

        foreach (var socketId in subscriberIds.Keys)
        {
            if (excludeSocketId is not null && string.Equals(socketId, excludeSocketId, StringComparison.Ordinal))
                continue;
            if (clients.TryGetValue(socketId, out var client))
                await client.SendTextAsync(frame, cancellationToken).ConfigureAwait(false);
        }
    }

    private Dictionary<string, PresenceMember> CollectPresenceMembers(string channelName)
    {
        var result = new Dictionary<string, PresenceMember>(StringComparer.Ordinal);
        if (!subscriptions.TryGetValue(channelName, out var subscriberIds))
            return result;

        foreach (var socketId in subscriberIds.Keys)
        {
            if (clients.TryGetValue(socketId, out var client)
                && client.Channels.TryGetValue(channelName, out var member)
                && member is not null)
                result[member.UserId] = member;
        }
        return result;
    }

    private bool HasPresenceUser(string channelName, string userId) =>
        CollectPresenceMembers(channelName).ContainsKey(userId);

    private static string GenerateSocketId()
    {
        var first = RandomNumberGenerator.GetInt32(100_000, 999_999);
        var second = RandomNumberGenerator.GetInt32(1_000_000, 9_999_999);
        return $"{first}.{second}";
    }

    private static async Task SendAndCloseAsync(
        WebSocket socket,
        string message,
        WebSocketCloseStatus status,
        string description,
        CancellationToken cancellationToken)
    {
        if (socket.State == WebSocketState.Open)
        {
            var bytes = Encoding.UTF8.GetBytes(message);
            await socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, cancellationToken).ConfigureAwait(false);
            try
            {
                await socket.CloseOutputAsync(status, description, cancellationToken).ConfigureAwait(false);
            }
            catch (WebSocketException)
            {
                // Client disconnected before close frame completed.
            }
            return;
        }
        await CloseQuietlyAsync(socket, status, description, cancellationToken).ConfigureAwait(false);
    }

    private static async Task CloseQuietlyAsync(WebSocket socket, WebSocketCloseStatus status, string description, CancellationToken cancellationToken)
    {
        if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            try
            {
                await socket.CloseAsync(status, description, cancellationToken).ConfigureAwait(false);
            }
            catch (WebSocketException)
            {
                // Client disconnected before close handshake completed.
            }
        }
    }
}
