using System.Collections.Concurrent;
using System.Net.WebSockets;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Configuration;

namespace Larasharp.Framework.Broadcasting.Server;

/// <summary>Built-in Pusher-protocol WebSocket server hub with channel subscriptions, presence tracking, whispers, and optional backplane fan-out.</summary>
public sealed class BroadcastWebSocketHub : IAsyncDisposable
{
    private static readonly TimeSpan ShutdownSessionDrainTimeout = TimeSpan.FromSeconds(2.5);

    private readonly WebSocketBroadcastOptions options;
    private readonly BroadcastBackplaneCoordinator backplane;
    private readonly TimeProvider timeProvider;
    private readonly ILogger<BroadcastWebSocketHub>? logger;
    private readonly ConcurrentDictionary<string, BroadcastClientConnection> clients = new(StringComparer.Ordinal);
    private readonly BroadcastSubscriptionIndex subscriptions;
    private readonly BroadcastFrameDispatcher dispatcher;
    private readonly CancellationTokenSource shutdownCts = new();
    private readonly Lock sessionGate = new();
    private TaskCompletionSource? sessionsDrained;
    private int activeSessions;
    private int disposed;

    public BroadcastWebSocketHub(
        WebSocketBroadcastOptions options,
        IBroadcastBackplane? backplane = null,
        TimeProvider? timeProvider = null,
        ILogger<BroadcastWebSocketHub>? logger = null)
        : this(options, backplane, timeProvider, logger, BroadcastPresenceProtocol.MaxSnapshotPartBytes)
    {
    }

    internal BroadcastWebSocketHub(
        WebSocketBroadcastOptions options, IBroadcastBackplane? backplane, TimeProvider? timeProvider,
        ILogger<BroadcastWebSocketHub>? logger, int maxSnapshotPartBytes,
        int maxPeers = BroadcastPresencePeerTracker.DefaultMaxPeers,
        int maxSnapshotParts = BroadcastPresencePeerTracker.DefaultMaxSnapshotParts)
    {
        ArgumentNullException.ThrowIfNull(options);
        (this.options, this.timeProvider, this.logger) = (options, timeProvider ?? TimeProvider.System, logger);
        var nodeId = Guid.NewGuid().ToString("N");
        subscriptions = new BroadcastSubscriptionIndex(
            nodeId, maxPeers, maxSnapshotParts,
            (kind, origin, limit) => BroadcastServerLog.LogPresenceLimitReached(logger, kind, origin, limit));
        this.backplane = new BroadcastBackplaneCoordinator(
            backplane, OnBackplaneMessageAsync, logger, () => !clients.IsEmpty, this.timeProvider,
            subscriptions.TryTakeDeltaBatch, subscriptions.CaptureLocalSnapshot, () => subscriptions.LocalPresenceSequence,
            ExpireDeadPeers, maxSnapshotPartBytes, nodeId);
        dispatcher = new BroadcastFrameDispatcher(options, subscriptions, this.backplane, clients, DeliverLocal, this.timeProvider, logger);
    }

    /// <summary>Gets the number of currently connected WebSocket clients.</summary>
    public int ConnectedCount => clients.Count;

    /// <summary>Gets whether this hub is connected to a multi-server broadcast backplane.</summary>
    public bool HasBackplane => backplane.HasBackplane;

    internal string NodeId => backplane.NodeId;
    internal int PeerCount => subscriptions.PeerCount;
    internal Action? BeforeRegisterClient { get; set; }
    internal Action<string>? BeforeBuildPresenceSnapshot { get; set; }

    internal Dictionary<string, PresenceMember> GetMergedPresenceMembers(string channelName) =>
        subscriptions.SnapshotMergedMembers(channelName);

    /// <summary>Subscribes to the configured <see cref="IBroadcastBackplane"/>, if any.</summary>
    public Task StartBackplaneAsync(CancellationToken cancellationToken = default) =>
        backplane.StartAsync(cancellationToken, forceAttempt: true);

    /// <summary>Handles an accepted WebSocket connection speaking the Pusher wire protocol.</summary>
    public Task HandleConnectionAsync(WebSocket socket, string appKey, CancellationToken cancellationToken = default) =>
        HandleConnectionAsync(socket, appKey, protocolVersion: null, cancellationToken);

    /// <summary>Handles an accepted WebSocket connection speaking the Pusher wire protocol with optional protocol version validation.</summary>
    public async Task HandleConnectionAsync(
        WebSocket socket,
        string appKey,
        string? protocolVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (!string.Equals(appKey, options.Key, StringComparison.Ordinal))
        {
            await BroadcastClientConnection.SendAndCloseUnregisteredAsync(socket, BroadcastProtocol.Error("Application key does not exist.", 4001),
                BroadcastProtocol.CloseUnknownAppKey, "Application does not exist", cancellationToken).ConfigureAwait(false);
            return;
        }
        if (!BroadcastProtocol.IsSupportedProtocolVersion(protocolVersion))
        {
            await BroadcastClientConnection.SendAndCloseUnregisteredAsync(socket, BroadcastProtocol.Error("Unsupported protocol version.", 4007),
                BroadcastProtocol.CloseUnsupportedProtocol, "Unsupported protocol version", cancellationToken).ConfigureAwait(false);
            return;
        }

        CancellationTokenSource? linkedCts = null;
        try
        {
            if (Volatile.Read(ref disposed) != 0 || cancellationToken.IsCancellationRequested)
            {
                await CloseDuringShutdownAsync(socket).ConfigureAwait(false);
                return;
            }
            linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, shutdownCts.Token);
            if (!await TryStartBackplaneForConnectionAsync(socket, linkedCts.Token).ConfigureAwait(false))
                return;
            using var client = new BroadcastClientConnection(BroadcastClientConnection.GenerateSocketId(), socket);
            await RunClientSessionAsync(client, linkedCts.Token).ConfigureAwait(false);
        }
        catch (ObjectDisposedException) when (Volatile.Read(ref disposed) != 0)
        {
            await CloseDuringShutdownAsync(socket).ConfigureAwait(false);
        }
        finally
        {
            linkedCts?.Dispose();
        }
    }

    /// <summary>Delivers an event to subscribed local clients and publishes to peer nodes through the backplane.</summary>
    public Task BroadcastAsync(
        IReadOnlyList<string> channels,
        string eventName,
        string dataJson,
        string? socketId = null,
        CancellationToken cancellationToken = default) =>
        BroadcastInternalAsync(channels, eventName, dataJson, socketId, userId: null, cancellationToken);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;

        await shutdownCts.CancelAsync().ConfigureAwait(false);
        await WaitForActiveSessionsAsync().ConfigureAwait(false);
        await backplane.DisposeAsync().ConfigureAwait(false);
        shutdownCts.Dispose();
    }

    private async Task<bool> TryStartBackplaneForConnectionAsync(WebSocket socket, CancellationToken connectionToken)
    {
        try
        {
            await backplane.StartAsync(connectionToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (connectionToken.IsCancellationRequested)
        {
            await CloseDuringShutdownAsync(socket).ConfigureAwait(false);
            return false;
        }
        if (connectionToken.IsCancellationRequested)
        {
            await CloseDuringShutdownAsync(socket).ConfigureAwait(false);
            return false;
        }
        return true;
    }

    private async Task RunClientSessionAsync(BroadcastClientConnection client, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref activeSessions);
        var receiveCts = new CancellationTokenSource();
        var receiveToken = receiveCts.Token;
        using var sendCts = new CancellationTokenSource();
        using var monitorCts = new CancellationTokenSource();
        var receiveCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closeInitiated = 0;
        Task serverCloseTask = Task.CompletedTask, sendLoop = Task.CompletedTask, idleMonitor = Task.CompletedTask;

        async Task CancelReceiveSafelyAsync()
        {
            try { await receiveCts.CancelAsync().ConfigureAwait(false); }
            catch (ObjectDisposedException) { }
        }

        async Task TriggerServerCloseAsync(WebSocketCloseStatus status, string description, string? errorPayload)
        {
            if (Interlocked.Exchange(ref closeInitiated, 1) != 0)
            {
                await Volatile.Read(ref serverCloseTask).ConfigureAwait(false);
                return;
            }
            var task = client.InitiateServerCloseAsync(status, description, errorPayload, receiveCompleted.Task, CancelReceiveSafelyAsync, receiveToken);
            Volatile.Write(ref serverCloseTask, task);
            await task.ConfigureAwait(false);
        }

        CancellationTokenRegistration shutdownRegistration = default;
        try
        {
            client.Touch(timeProvider);
            client.SetOverflowHandler(() => _ = TriggerServerCloseAsync(
                BroadcastProtocol.CloseOutboundQueueOverflow, "Outbound queue overflow", BroadcastProtocol.Error("Outbound queue overflow.", 4100)));
            BeforeRegisterClient?.Invoke();
            clients[client.SocketId] = client;
            _ = EnsureBackplaneStartedAfterRegistrationAsync(cancellationToken);
            BroadcastingTelemetry.ConnectionOpened();
            shutdownRegistration = cancellationToken.Register(() =>
                _ = TriggerServerCloseAsync(BroadcastProtocol.CloseServerShutdown, "Server shutting down", null));
            sendLoop = client.RunSendLoopAsync(
                sendCts.Token,
                (channelName, generation) =>
                {
                    BeforeBuildPresenceSnapshot?.Invoke(channelName);
                    return subscriptions.BuildPresenceSnapshot(client, channelName, generation);
                },
                (channelName, error) =>
                {
                    BroadcastServerLog.LogPresenceSnapshotFailed(logger, client.SocketId, channelName, error);
                    _ = TriggerServerCloseAsync(
                        BroadcastProtocol.CloseSnapshotFailed,
                        "Failed to build presence snapshot",
                        BroadcastProtocol.Error("Failed to build presence snapshot.", 4100));
                });
            if (options.ActivityTimeout > TimeSpan.Zero)
            {
                idleMonitor = client.RunIdleMonitorAsync(timeProvider, options.ActivityTimeout, options.PingInterval,
                    () => TriggerServerCloseAsync(BroadcastProtocol.ClosePongTimeout, "Pong reply not received",
                        BroadcastProtocol.Error("Connection timed out due to inactivity.", 4201)), monitorCts.Token);
            }
            var timeout = Math.Max(1, (int)options.ActivityTimeout.TotalSeconds);
            await client.SendTextAsync(BroadcastProtocol.ConnectionEstablished(client.SocketId, timeout), sendCts.Token).ConfigureAwait(false);
            await dispatcher.ReceiveLoopAsync(client, () => Volatile.Read(ref closeInitiated) != 0, receiveCts.Token).ConfigureAwait(false);
        }
        catch (WebSocketException) { }
        catch (OperationCanceledException) when (receiveCts.IsCancellationRequested || sendCts.IsCancellationRequested || cancellationToken.IsCancellationRequested) { }
        finally
        {
            receiveCompleted.TrySetResult();
            try
            {
                await shutdownRegistration.DisposeAsync().ConfigureAwait(false);
                await monitorCts.CancelAsync().ConfigureAwait(false);
                await idleMonitor.ConfigureAwait(false);
                await Volatile.Read(ref serverCloseTask).ConfigureAwait(false);
                await sendCts.CancelAsync().ConfigureAwait(false);
                client.CompleteOutbound();
                await sendLoop.ConfigureAwait(false);
            }
            finally
            {
                receiveCts.Dispose();
                dispatcher.UnsubscribeAll(client);
                clients.TryRemove(client.SocketId, out _);
                BroadcastingTelemetry.ConnectionClosed();
                if (Interlocked.Decrement(ref activeSessions) == 0)
                {
                    lock (sessionGate)
                        sessionsDrained?.TrySetResult();
                }
            }
        }
    }

    private async Task EnsureBackplaneStartedAfterRegistrationAsync(CancellationToken cancellationToken)
    {
        try { await backplane.StartAsync(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
    }

    private async Task WaitForActiveSessionsAsync()
    {
        if (Volatile.Read(ref activeSessions) == 0)
            return;

        Task drainTask;
        lock (sessionGate)
        {
            if (Volatile.Read(ref activeSessions) == 0)
                return;
            sessionsDrained ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            drainTask = sessionsDrained.Task;
        }
        using var timeoutCts = new CancellationTokenSource(ShutdownSessionDrainTimeout);
        await Task.WhenAny(drainTask, Task.Delay(Timeout.InfiniteTimeSpan, timeoutCts.Token)).ConfigureAwait(false);
    }

    private static async Task CloseDuringShutdownAsync(WebSocket socket)
    {
        using var closeCts = new CancellationTokenSource(BroadcastClientConnection.CloseHandshakeTimeout);
        await BroadcastClientConnection.SendAndCloseUnregisteredAsync(
            socket, message: null, BroadcastProtocol.CloseServerShutdown, "Server shutting down", closeCts.Token).ConfigureAwait(false);
    }

    private async Task BroadcastInternalAsync(
        IReadOnlyList<string> channels, string eventName, string dataJson, string? socketId, string? userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(channels);
        BroadcastPayloadBuilder.ValidateEventName(eventName);
        ArgumentNullException.ThrowIfNull(dataJson);

        DeliverLocal(channels, eventName, dataJson, socketId, userId);
        await backplane.PublishAsync(channels, eventName, dataJson, socketId, userId, cancellationToken).ConfigureAwait(false);
    }

    private Task OnBackplaneMessageAsync(BroadcastBackplaneMessage message)
    {
        if (BroadcastPresenceProtocol.IsPresenceEvent(message.EventName))
        {
            HandlePresenceBackplaneMessage(message);
            return Task.CompletedTask;
        }
        if (message.EventName.StartsWith("pusher_internal:", StringComparison.Ordinal))
            return Task.CompletedTask;

        DeliverLocal(message.Channels, message.EventName, message.DataJson, message.SocketId, message.UserId);
        return Task.CompletedTask;
    }

    private void HandlePresenceBackplaneMessage(BroadcastBackplaneMessage message)
    {
        if (string.Equals(message.EventName, BroadcastPresenceProtocol.EventSyncRequest, StringComparison.Ordinal))
        {
            if (BroadcastPresenceProtocol.TryParseSyncRequest(message.DataJson, out var targetNodeId))
                backplane.OnSyncRequestReceived(targetNodeId);
            return;
        }

        var (overflowed, shouldRequestSync) = subscriptions.ApplyRemotePresenceMessage(message, timeProvider, clients);
        BroadcastFrameDispatcher.NotifyOverflowedClients(overflowed);
        if (shouldRequestSync)
            backplane.RequestPeerSync(message.OriginNodeId);
    }

    private void ExpireDeadPeers() =>
        BroadcastFrameDispatcher.NotifyOverflowedClients(
            subscriptions.ExpireDeadPeers(BroadcastPresenceSync.PeerTimeout, timeProvider, clients));

    private void DeliverLocal(IReadOnlyList<string> channels, string eventName, string dataJson, string? excludeSocketId, string? userId = null)
    {
        foreach (var channelName in channels)
        {
            var frame = BroadcastProtocol.ChannelEvent(channelName, eventName, dataJson, userId);
            BroadcastFrameDispatcher.NotifyOverflowedClients(subscriptions.EnqueueToChannel(channelName, frame, excludeSocketId, isProtected: false, clients));
        }
    }
}
