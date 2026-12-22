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
    private readonly BroadcastSubscriptionIndex subscriptions = new();
    private readonly SemaphoreSlim backplaneLock = new(1, 1);
    private IAsyncDisposable? backplaneSubscription;
    private int disposed;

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
        if (backplane is null || Volatile.Read(ref backplaneSubscription) is not null || Volatile.Read(ref disposed) != 0)
            return;

        await backplaneLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (backplaneSubscription is not null || Volatile.Read(ref disposed) != 0)
                return;
            backplaneSubscription = await backplane.SubscribeAsync(OnBackplaneMessageAsync, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            backplaneLock.Release();
        }
    }

    /// <summary>Handles an accepted WebSocket connection speaking the Pusher wire protocol.</summary>
    public async Task HandleConnectionAsync(WebSocket socket, string appKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (!string.Equals(appKey, options.Key, StringComparison.Ordinal))
        {
            await SendAndCloseUnregisteredAsync(socket, BroadcastProtocol.Error("Application key does not exist.", 4001),
                WebSocketCloseStatus.PolicyViolation, "Invalid application key", cancellationToken).ConfigureAwait(false);
            return;
        }

        await StartBackplaneAsync(cancellationToken).ConfigureAwait(false);

        var socketId = GenerateSocketId();
        using var client = new BroadcastClientConnection(socketId, socket);
        clients[socketId] = client;
        BroadcastingTelemetry.ConnectionOpened();
        var sendLoop = client.RunSendLoopAsync(cancellationToken);
        try
        {
            var timeout = Math.Max(1, (int)options.ActivityTimeout.TotalSeconds);
            await client.SendTextAsync(BroadcastProtocol.ConnectionEstablished(socketId, timeout), cancellationToken).ConfigureAwait(false);
            await ReceiveLoopAsync(client, cancellationToken).ConfigureAwait(false);
        }
        catch (WebSocketException)
        {
            // Client disconnected abruptly without completing a close handshake.
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Connection cancelled by host shutdown or request abort.
        }
        finally
        {
            clients.TryRemove(socketId, out _);
            BroadcastingTelemetry.ConnectionClosed();
            CleanupClient(client);
            client.CompleteOutbound();
            await sendLoop.ConfigureAwait(false);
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

        DeliverLocal(channels, eventName, dataJson, socketId);
        if (backplane is not null)
        {
            var envelope = new BroadcastBackplaneMessage(nodeId, [.. channels], eventName, dataJson, socketId);
            await backplane.PublishAsync(envelope, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;

        await backplaneLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (backplaneSubscription is not null)
            {
                await backplaneSubscription.DisposeAsync().ConfigureAwait(false);
                backplaneSubscription = null;
            }
        }
        finally
        {
            backplaneLock.Release();
            backplaneLock.Dispose();
        }
    }

    private Task OnBackplaneMessageAsync(BroadcastBackplaneMessage message)
    {
        if (!string.Equals(message.OriginNodeId, nodeId, StringComparison.Ordinal))
            DeliverLocal(message.Channels, message.EventName, message.DataJson, message.SocketId);
        return Task.CompletedTask;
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
                    await client.CloseQuietlyAsync(WebSocketCloseStatus.NormalClosure, "Closed", cancellationToken).ConfigureAwait(false);
                    return;
                }
                if (stream.Length + result.Count > options.MaxMessageBytes)
                {
                    await client.SendAndCloseAsync(BroadcastProtocol.Error("Payload exceeds maximum allowed size.", 4301),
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
            "pusher:unsubscribe" => HandleUnsubscribe(client, data),
            _ when eventName.StartsWith("client-", StringComparison.Ordinal) =>
                HandleWhisperAsync(client, channel, eventName, rawData, cancellationToken),
            _ => Task.CompletedTask,
        };
    }

    private async Task HandleSubscribeAsync(BroadcastClientConnection client, JsonElement data, CancellationToken cancellationToken)
    {
        if (!BroadcastProtocol.TryParseSubscribe(data, out var channelName, out var auth, out var channelData)
            || !BroadcastSigning.IsValidChannelName(channelName))
        {
            await client.SendTextAsync(BroadcastProtocol.Error("Invalid subscribe payload.", 4200), cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!Channel.IsPresence(channelName) && !string.IsNullOrEmpty(channelData))
        {
            await client.SendTextAsync(BroadcastProtocol.Error("Channel data is only allowed for presence channels.", 4009), cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!TryAuthorizeSubscription(client, channelName, auth, channelData, out var member, out var errorMessage))
        {
            await client.SendTextAsync(BroadcastProtocol.Error(errorMessage, 4009), cancellationToken).ConfigureAwait(false);
            return;
        }

        var (isNewPresenceUser, members) = subscriptions.Register(client, channelName, member, clients);
        if (Channel.IsPresence(channelName))
        {
            await client.SendTextAsync(BroadcastProtocol.SubscriptionSucceeded(channelName, members), cancellationToken).ConfigureAwait(false);
            if (isNewPresenceUser && member is not null)
                SendToChannel(channelName, BroadcastProtocol.MemberAdded(channelName, member), client.SocketId);
            return;
        }

        await client.SendTextAsync(BroadcastProtocol.SubscriptionSucceeded(channelName), cancellationToken).ConfigureAwait(false);
    }

    private bool TryAuthorizeSubscription(
        BroadcastClientConnection client,
        string channelName,
        string? auth,
        string? channelData,
        out PresenceMember? member,
        out string errorMessage)
    {
        member = null;
        errorMessage = "";
        if (!Channel.RequiresAuthorization(channelName))
            return true;

        if (!BroadcastSigning.VerifyChannelAuth(options.Key, options.Secret, channelName, client.SocketId, auth, channelData))
        {
            errorMessage = "Subscription authorization failed.";
            return false;
        }

        if (Channel.IsPresence(channelName) && !BroadcastProtocol.TryParsePresenceMember(channelData, out member))
        {
            errorMessage = "Invalid presence channel_data.";
            return false;
        }

        return true;
    }

    private Task HandleUnsubscribe(BroadcastClientConnection client, JsonElement data)
    {
        if (BroadcastProtocol.TryParseSubscribe(data, out var channelName, out _, out _))
            UnsubscribeChannel(client, channelName);
        return Task.CompletedTask;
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

    private void CleanupClient(BroadcastClientConnection client)
    {
        foreach (var channelName in client.Channels.Keys.ToArray())
            UnsubscribeChannel(client, channelName);
    }

    private void UnsubscribeChannel(BroadcastClientConnection client, string channelName)
    {
        var (removed, member, broadcastRemoval) = subscriptions.Unsubscribe(client, channelName, clients);
        if (removed && broadcastRemoval && member is not null)
            SendToChannel(channelName, BroadcastProtocol.MemberRemoved(channelName, member.UserId), client.SocketId);
    }

    private void DeliverLocal(IReadOnlyList<string> channels, string eventName, string dataJson, string? excludeSocketId)
    {
        foreach (var channelName in channels)
            SendToChannel(channelName, BroadcastProtocol.ChannelEvent(channelName, eventName, dataJson), excludeSocketId);
    }

    private void SendToChannel(string channelName, string frame, string? excludeSocketId)
    {
        foreach (var socketId in subscriptions.SnapshotSubscribers(channelName))
        {
            if (excludeSocketId is not null && string.Equals(socketId, excludeSocketId, StringComparison.Ordinal))
                continue;
            if (clients.TryGetValue(socketId, out var client))
                client.EnqueueText(frame);
        }
    }

    private static string GenerateSocketId()
    {
        var first = RandomNumberGenerator.GetInt32(100_000, 999_999);
        var second = RandomNumberGenerator.GetInt32(1_000_000, 9_999_999);
        return $"{first}.{second}";
    }

    private static async Task SendAndCloseUnregisteredAsync(
        WebSocket socket,
        string message,
        WebSocketCloseStatus status,
        string description,
        CancellationToken cancellationToken)
    {
        try
        {
            if (socket.State == WebSocketState.Open)
            {
                var bytes = Encoding.UTF8.GetBytes(message);
                await socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, cancellationToken).ConfigureAwait(false);
                await socket.CloseOutputAsync(status, description, cancellationToken).ConfigureAwait(false);
                return;
            }
            if (socket.State == WebSocketState.CloseReceived)
                await socket.CloseAsync(status, description, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or InvalidOperationException)
        {
            // Client disconnected before close handshake completed.
        }
    }
}
