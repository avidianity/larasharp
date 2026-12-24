using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using Larasharp.Framework.Configuration;

namespace Larasharp.Framework.Broadcasting.Server;

internal sealed class BroadcastFrameDispatcher(
    WebSocketBroadcastOptions options,
    BroadcastSubscriptionIndex subscriptions,
    BroadcastBackplaneCoordinator backplane,
    ConcurrentDictionary<string, BroadcastClientConnection> clients,
    Action<IReadOnlyList<string>, string, string, string?, string?> deliverLocal,
    TimeProvider timeProvider,
    ILogger? logger)
{
    internal async Task ReceiveLoopAsync(BroadcastClientConnection client, Func<bool> isClosing, CancellationToken cancellationToken)
    {
        var buffer = new byte[Math.Min(options.MaxMessageBytes, 8192)];
        using var stream = new MemoryStream();
        while (client.Socket.State is WebSocketState.Open or WebSocketState.CloseSent && !cancellationToken.IsCancellationRequested)
        {
            var (closed, text) = await client.ReceiveTextFrameAsync(buffer, stream, options.MaxMessageBytes, cancellationToken).ConfigureAwait(false);
            if (closed)
                return;
            client.Touch(timeProvider);
            if (text is not null && !isClosing())
                DispatchClientMessage(client, text);
        }
    }

    internal void UnsubscribeAll(BroadcastClientConnection client)
    {
        foreach (var channelKey in client.Channels.Keys.ToArray())
            UnsubscribeChannel(client, channelKey);
    }

    internal static void NotifyOverflowedClients(List<BroadcastClientConnection>? overflowed)
    {
        if (overflowed is null)
            return;
        foreach (var client in overflowed)
            client.NotifyOverflow();
    }

    private void DispatchClientMessage(BroadcastClientConnection client, string text)
    {
        try
        {
            HandleMessage(client, text);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            BroadcastServerLog.LogMessageHandlingFailed(logger, client.SocketId, error);
            EnqueueReply(client, BroadcastProtocol.Error("Failed to process protocol message.", 4200));
        }
    }

    private void HandleMessage(BroadcastClientConnection client, string text)
    {
        if (!BroadcastProtocol.TryParseFrame(text, out var eventName, out var channel, out var data, out var rawData))
        {
            EnqueueReply(client, BroadcastProtocol.Error("Invalid protocol message.", 4200));
            return;
        }

        switch (eventName)
        {
            case "pusher:ping":
                EnqueueReply(client, BroadcastProtocol.Pong());
                break;
            case "pusher:pong":
                break;
            case "pusher:subscribe":
                HandleSubscribe(client, data);
                break;
            case "pusher:unsubscribe":
                HandleUnsubscribe(client, data);
                break;
            default:
                if (eventName.StartsWith("client-", StringComparison.Ordinal))
                    HandleWhisper(client, channel, eventName, rawData);
                break;
        }
    }

    private void HandleSubscribe(BroadcastClientConnection client, JsonElement data)
    {
        if (!BroadcastSubscriptionIndex.TryValidateSubscribe(options, client, data, out var channelName, out var member, out var errorMessage, out var errorCode))
        {
            SendSubscriptionRefusal(client, channelName, errorMessage, errorCode);
            return;
        }
        if (!subscriptions.TryRegisterAndNotify(options, client, client.KeyOf(channelName), member, clients, backplane.NotifyLocalPresenceChanged, out var overflowed, out errorMessage, out errorCode))
        {
            SendSubscriptionRefusal(client, channelName, errorMessage, errorCode);
            return;
        }
        NotifyOverflowedClients(overflowed);
    }

    private static void SendSubscriptionRefusal(BroadcastClientConnection client, string channelName, string errorMessage, int errorCode)
    {
        EnqueueReply(client, BroadcastProtocol.Error(errorMessage, errorCode));
        if (BroadcastSigning.IsValidChannelName(channelName))
            EnqueueReply(client, BroadcastProtocol.SubscriptionError(channelName, errorMessage, errorCode));
    }

    private void HandleUnsubscribe(BroadcastClientConnection client, JsonElement data)
    {
        if (BroadcastProtocol.TryParseSubscribe(data, out var channelName, out _, out _))
            UnsubscribeChannel(client, client.KeyOf(channelName));
    }

    private void HandleWhisper(BroadcastClientConnection client, string? channelName, string eventName, string rawData)
    {
        if (string.IsNullOrWhiteSpace(channelName) || !Channel.RequiresAuthorization(channelName)
            || Channel.IsEncryptedPrivate(channelName) || !client.Channels.TryGetValue(client.KeyOf(channelName), out var member))
        {
            EnqueueReply(client, BroadcastProtocol.Error("Client events require an authorized private or presence subscription.", 4009));
            return;
        }
        var userId = Channel.IsPresence(channelName) ? member?.UserId : null;
        var channelKey = client.KeyOf(channelName);
        deliverLocal([channelKey], eventName, rawData, client.SocketId, userId);
        backplane.TryEnqueueWhisperPublish(channelKey, eventName, rawData, client.SocketId, userId);
    }

    private void UnsubscribeChannel(BroadcastClientConnection client, string channelKey) =>
        NotifyOverflowedClients(subscriptions.UnsubscribeAndNotify(client, channelKey, clients, backplane.NotifyLocalPresenceChanged));

    private static void EnqueueReply(BroadcastClientConnection client, string payload)
    {
        if (client.EnqueueText(payload, isProtected: true))
            client.NotifyOverflow();
    }
}
