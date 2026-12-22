using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Configuration;

namespace Larasharp.Framework.Broadcasting.Server;

/// <summary>Built-in Pusher-protocol WebSocket server hub with channel subscriptions, presence tracking, whispers, and optional backplane fan-out.</summary>
public sealed class BroadcastWebSocketHub : IAsyncDisposable
{
    private readonly WebSocketBroadcastOptions options;
    private readonly BroadcastBackplaneCoordinator backplane;
    private readonly TimeProvider timeProvider;
    private readonly ILogger<BroadcastWebSocketHub>? logger;
    private readonly ConcurrentDictionary<string, BroadcastClientConnection> clients = new(StringComparer.Ordinal);
    private readonly BroadcastSubscriptionIndex subscriptions = new();

    public BroadcastWebSocketHub(
        WebSocketBroadcastOptions options,
        IBroadcastBackplane? backplane = null,
        TimeProvider? timeProvider = null,
        ILogger<BroadcastWebSocketHub>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        this.options = options;
        this.timeProvider = timeProvider ?? TimeProvider.System;
        this.logger = logger;
        this.backplane = new BroadcastBackplaneCoordinator(backplane, OnBackplaneMessageAsync, logger);
    }

    /// <summary>Gets the number of currently connected WebSocket clients.</summary>
    public int ConnectedCount => clients.Count;

    /// <summary>Subscribes to the configured <see cref="IBroadcastBackplane"/>, if any.</summary>
    public Task StartBackplaneAsync(CancellationToken cancellationToken = default) =>
        backplane.StartAsync(cancellationToken);

    /// <summary>Handles an accepted WebSocket connection speaking the Pusher wire protocol.</summary>
    public async Task HandleConnectionAsync(WebSocket socket, string appKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (!string.Equals(appKey, options.Key, StringComparison.Ordinal))
        {
            await BroadcastClientConnection.SendAndCloseUnregisteredAsync(socket, BroadcastProtocol.Error("Application key does not exist.", 4001),
                WebSocketCloseStatus.PolicyViolation, "Invalid application key", cancellationToken).ConfigureAwait(false);
            return;
        }

        await StartBackplaneAsync(cancellationToken).ConfigureAwait(false);

        var socketId = BroadcastClientConnection.GenerateSocketId();
        var client = new BroadcastClientConnection(socketId, socket);
        var connectionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var monitorCts = CancellationTokenSource.CreateLinkedTokenSource(connectionCts.Token);
        Task sendLoop = Task.CompletedTask;
        Task idleMonitor = Task.CompletedTask;
        try
        {
            client.Touch(timeProvider);
            clients[socketId] = client;
            BroadcastingTelemetry.ConnectionOpened();
            sendLoop = client.RunSendLoopAsync(connectionCts.Token);
            if (options.ActivityTimeout > TimeSpan.Zero)
            {
                idleMonitor = client.RunIdleMonitorAsync(
                    timeProvider,
                    options.ActivityTimeout,
                    options.PingInterval,
                    connectionCts.CancelAsync,
                    monitorCts.Token);
            }
            var timeout = Math.Max(1, (int)options.ActivityTimeout.TotalSeconds);
            await client.SendTextAsync(BroadcastProtocol.ConnectionEstablished(socketId, timeout), connectionCts.Token).ConfigureAwait(false);
            await ReceiveLoopAsync(client, connectionCts.Token).ConfigureAwait(false);
        }
        catch (WebSocketException)
        {
            // Client disconnected abruptly without completing a close handshake.
        }
        catch (OperationCanceledException) when (connectionCts.IsCancellationRequested)
        {
            // Connection cancelled by host shutdown, request abort, or idle timeout.
        }
        finally
        {
            await monitorCts.CancelAsync().ConfigureAwait(false);
            await idleMonitor.ConfigureAwait(false);
            clients.TryRemove(socketId, out _);
            BroadcastingTelemetry.ConnectionClosed();
            await CleanupClientAsync(client).ConfigureAwait(false);
            client.CompleteOutbound();
            await sendLoop.ConfigureAwait(false);
            monitorCts.Dispose();
            connectionCts.Dispose();
            client.Dispose();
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
        await backplane.PublishAsync(channels, eventName, dataJson, socketId, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => backplane.DisposeAsync();

    private Task OnBackplaneMessageAsync(BroadcastBackplaneMessage message)
    {
        DeliverLocal(message.Channels, message.EventName, message.DataJson, message.SocketId);
        return Task.CompletedTask;
    }

    private async Task ReceiveLoopAsync(BroadcastClientConnection client, CancellationToken cancellationToken)
    {
        var buffer = new byte[Math.Min(options.MaxMessageBytes, 8192)];
        using var stream = new MemoryStream();

        while (client.Socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
        {
            var (closed, text) = await client.ReceiveTextFrameAsync(buffer, stream, options.MaxMessageBytes, cancellationToken).ConfigureAwait(false);
            if (closed)
                return;
            client.Touch(timeProvider);
            if (text is not null)
                await DispatchClientMessageAsync(client, text, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task DispatchClientMessageAsync(BroadcastClientConnection client, string text, CancellationToken cancellationToken)
    {
        try
        {
            await HandleMessageAsync(client, text, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            BroadcastBackplaneCoordinator.LogMessageHandlingFailed(logger, client.SocketId, error);
            await client.SendTextAsync(BroadcastProtocol.Error("Failed to process protocol message.", 4200), cancellationToken).ConfigureAwait(false);
        }
    }

    private Task HandleMessageAsync(BroadcastClientConnection client, string text, CancellationToken cancellationToken)
    {
        if (!BroadcastProtocol.TryParseFrame(text, out var eventName, out var channel, out var data, out var rawData))
            return client.SendTextAsync(BroadcastProtocol.Error("Invalid protocol message.", 4200), cancellationToken);

        return eventName switch
        {
            "pusher:ping" => client.SendTextAsync(BroadcastProtocol.Pong(), cancellationToken),
            "pusher:pong" => Task.CompletedTask,
            "pusher:subscribe" => HandleSubscribeAsync(client, data, cancellationToken),
            "pusher:unsubscribe" => HandleUnsubscribeAsync(client, data, cancellationToken),
            _ when eventName.StartsWith("client-", StringComparison.Ordinal) =>
                HandleWhisperAsync(client, channel, eventName, rawData, cancellationToken),
            _ => Task.CompletedTask,
        };
    }

    private async Task HandleSubscribeAsync(BroadcastClientConnection client, JsonElement data, CancellationToken cancellationToken)
    {
        if (!TryValidateSubscribe(client, data, out var channelName, out var member, out var errorMessage, out var errorCode))
        {
            await client.SendTextAsync(BroadcastProtocol.Error(errorMessage, errorCode), cancellationToken).ConfigureAwait(false);
            return;
        }

        var (isNewPresenceUser, members) = subscriptions.Register(client, channelName, member, clients);
        if (!Channel.IsPresence(channelName))
        {
            await client.SendTextAsync(BroadcastProtocol.SubscriptionSucceeded(channelName), cancellationToken).ConfigureAwait(false);
            return;
        }

        await client.SendTextAsync(BroadcastProtocol.SubscriptionSucceeded(channelName, members), cancellationToken).ConfigureAwait(false);
        if (isNewPresenceUser && member is not null)
            await BroadcastAsync([channelName], "pusher_internal:member_added", BroadcastProtocol.MemberAddedData(member), client.SocketId, cancellationToken).ConfigureAwait(false);
    }

    private bool TryValidateSubscribe(
        BroadcastClientConnection client,
        JsonElement data,
        out string channelName,
        out PresenceMember? member,
        out string errorMessage,
        out int errorCode)
    {
        member = null;
        errorCode = 4009;
        if (!BroadcastProtocol.TryParseSubscribe(data, out channelName, out var auth, out var channelData)
            || !BroadcastSigning.IsValidChannelName(channelName))
        {
            errorMessage = "Invalid subscribe payload.";
            errorCode = 4200;
            return false;
        }

        if (!Channel.IsPresence(channelName) && !string.IsNullOrEmpty(channelData))
        {
            errorMessage = "Channel data is only allowed for presence channels.";
            return false;
        }

        if (!TryAuthorizeSubscription(client, channelName, auth, channelData, out member, out errorMessage))
            return false;

        if (options.MaxChannelsPerConnection > 0
            && !client.Channels.ContainsKey(channelName)
            && client.Channels.Count >= options.MaxChannelsPerConnection)
        {
            errorMessage = "Maximum channel subscriptions per connection exceeded.";
            errorCode = 4301;
            return false;
        }

        return true;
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

    private Task HandleUnsubscribeAsync(BroadcastClientConnection client, JsonElement data, CancellationToken cancellationToken)
    {
        if (BroadcastProtocol.TryParseSubscribe(data, out var channelName, out _, out _))
            return UnsubscribeChannelAsync(client, channelName, cancellationToken);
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

    private async Task CleanupClientAsync(BroadcastClientConnection client)
    {
        foreach (var channelName in client.Channels.Keys.ToArray())
            await UnsubscribeChannelAsync(client, channelName, CancellationToken.None).ConfigureAwait(false);
    }

    private Task UnsubscribeChannelAsync(BroadcastClientConnection client, string channelName, CancellationToken cancellationToken)
    {
        var (removed, member, broadcastRemoval) = subscriptions.Unsubscribe(client, channelName, clients);
        if (removed && broadcastRemoval && member is not null)
            return BroadcastAsync([channelName], "pusher_internal:member_removed", BroadcastProtocol.MemberRemovedData(member.UserId), client.SocketId, cancellationToken);
        return Task.CompletedTask;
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
}
