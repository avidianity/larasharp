using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Configuration;

namespace Larasharp.Framework.Broadcasting.Drivers;

/// <summary>Broadcasts events directly through the built-in Pusher-protocol WebSocket server hub.</summary>
public sealed class WebSocketBroadcastDriver : IBroadcastDriver
{
    private readonly BroadcastWebSocketHub hub;
    private readonly WebSocketBroadcastOptions options;

    public WebSocketBroadcastDriver(BroadcastWebSocketHub hub, WebSocketBroadcastOptions options)
    {
        ArgumentNullException.ThrowIfNull(hub);
        ArgumentNullException.ThrowIfNull(options);
        this.hub = hub;
        this.options = options;
    }

    /// <inheritdoc />
    public string Name => "websocket";

    /// <inheritdoc />
    public Task BroadcastAsync(
        IReadOnlyList<string> channels,
        string eventName,
        IReadOnlyDictionary<string, object?> payload,
        string? socketId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(channels);
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);
        ArgumentNullException.ThrowIfNull(payload);
        if (channels.Count == 0)
            return Task.CompletedTask;

        var dataJson = BroadcastPayloadBuilder.SerializePayload(payload);
        return hub.BroadcastAsync(channels, eventName, dataJson, socketId, cancellationToken);
    }

    /// <inheritdoc />
    public Task<BroadcastAuthResult> AuthorizeAsync(
        string channelName,
        string socketId,
        object? channelData = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(BroadcastSigning.Authorize(options.Key, options.Secret, channelName, socketId, channelData));
    }
}
