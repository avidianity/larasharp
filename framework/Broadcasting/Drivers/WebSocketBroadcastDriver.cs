using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Broadcasting.Drivers;

/// <summary>Broadcasts events directly through the built-in Pusher-protocol WebSocket server hub.</summary>
public sealed class WebSocketBroadcastDriver : IBroadcastDriver, ISingleServerOnly
{
    private readonly BroadcastWebSocketHub hub;
    private readonly WebSocketBroadcastOptions options;
    private readonly Secret? encryptionMasterKey;
    private readonly IIsolationScope isolation;

    public WebSocketBroadcastDriver(BroadcastWebSocketHub hub, WebSocketBroadcastOptions options)
        : this(hub, options, encryptionMasterKey: null)
    {
    }

    public WebSocketBroadcastDriver(
        BroadcastWebSocketHub hub, WebSocketBroadcastOptions options, Secret? encryptionMasterKey, IIsolationScope? isolationScope = null)
    {
        ArgumentNullException.ThrowIfNull(hub);
        ArgumentNullException.ThrowIfNull(options);
        this.hub = hub;
        this.options = options;
        this.encryptionMasterKey = encryptionMasterKey;
        isolation = isolationScope ?? NullIsolationScope.Instance;
    }

    private Secret? MasterKey => BroadcastScopeSecrets.MasterKey(encryptionMasterKey, isolation.Current);

    /// <inheritdoc />
    public string Name => "websocket";

    public bool IsSingleServerOnly => !hub.HasBackplane;
    public string SingleServerReason => "WebSocketBroadcastDriver delivers messages only to clients connected to the same process without a backplane.";
    public string SingleServerFix => "Configure REDIS_CONNECTION so RedisBroadcastBackplane fans out messages across servers, or register a custom IBroadcastBackplane.";

    /// <inheritdoc />
    public async Task BroadcastAsync(
        IReadOnlyList<string> channels,
        string eventName,
        IReadOnlyDictionary<string, object?> payload,
        string? socketId = null,
        CancellationToken cancellationToken = default)
    {
        BroadcastPayloadBuilder.ValidateEventName(eventName);
        var (plainChannels, encryptedDeliveries, dataJson) = BroadcastSigning.PrepareDeliveries(
            channels, eventName, payload, MasterKey);
        foreach (var (channel, encryptedJson) in encryptedDeliveries)
            await hub.BroadcastAsync([channel], eventName, encryptedJson, socketId, cancellationToken).ConfigureAwait(false);

        if (plainChannels.Count > 0)
            await hub.BroadcastAsync(plainChannels, eventName, dataJson, socketId, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<BroadcastAuthResult> AuthorizeAsync(
        string channelName,
        string socketId,
        object? channelData = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(BroadcastSigning.Authorize(
            options.Key, BroadcastScopeSecrets.Signing(options.Secret, isolation.Current), channelName, socketId, channelData, MasterKey));
    }
}
