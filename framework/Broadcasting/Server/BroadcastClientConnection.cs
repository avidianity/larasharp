using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.Broadcasting.Server;

internal sealed class BroadcastClientConnection(
    string socketId,
    WebSocket socket,
    int maxOutboundBytes = BroadcastOutboundQueue.DefaultMaxBytes) : IDisposable
{
    internal const int OutboundQueueCapacity = BroadcastOutboundQueue.DefaultOrdinaryCapacity;
    internal static readonly TimeSpan CloseHandshakeTimeout = TimeSpan.FromSeconds(1);

    private readonly SemaphoreSlim sendLock = new(1, 1);
    private readonly BroadcastOutboundQueue outbound = new(OutboundQueueCapacity, BroadcastOutboundQueue.DefaultProtectedCapacity, maxOutboundBytes);
    private readonly TaskCompletionSource outboundDrained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Action? onOverflow;
    private int disposed, sendLoopStarted;
    private long lastActivityTimestamp;

    internal string SocketId { get; } = socketId;
    internal WebSocket Socket { get; } = socket;
    internal BroadcastOutboundQueue Outbound => outbound;
    internal ConcurrentDictionary<string, PresenceMember?> Channels { get; } = new(StringComparer.Ordinal);

    internal void SetOverflowHandler(Action handler) => onOverflow = handler;

    internal void NotifyOverflow() => onOverflow?.Invoke();

    internal void Touch(TimeProvider timeProvider) =>
        Volatile.Write(ref lastActivityTimestamp, timeProvider.GetTimestamp());

    internal TimeSpan GetIdleTime(TimeProvider timeProvider) =>
        timeProvider.GetElapsedTime(Volatile.Read(ref lastActivityTimestamp));

    internal async Task RunIdleMonitorAsync(
        TimeProvider timeProvider, TimeSpan activityTimeout, TimeSpan pingInterval, Func<Task> onIdleTimeout, CancellationToken monitorToken)
    {
        var pingGrace = pingInterval > TimeSpan.Zero ? pingInterval : activityTimeout;
        try
        {
            while (!monitorToken.IsCancellationRequested && Socket.State == WebSocketState.Open)
            {
                var remaining = activityTimeout - GetIdleTime(timeProvider);
                if (remaining > TimeSpan.Zero)
                {
                    await Task.Delay(remaining, timeProvider, monitorToken).ConfigureAwait(false);
                    continue;
                }

                var pingSent = await TrySendPingWithinGraceAsync(timeProvider, pingGrace, monitorToken).ConfigureAwait(false);
                if (!pingSent)
                {
                    if (GetIdleTime(timeProvider) < activityTimeout)
                        continue;
                    AbortQuietly();
                    await onIdleTimeout().ConfigureAwait(false);
                    return;
                }

                await Task.Delay(pingGrace, timeProvider, monitorToken).ConfigureAwait(false);
                if (GetIdleTime(timeProvider) < activityTimeout)
                    continue;

                await onIdleTimeout().ConfigureAwait(false);
                return;
            }
        }
        catch (OperationCanceledException)
        {
            // Connection closed or cancelled.
        }
    }

    private async Task<bool> TrySendPingWithinGraceAsync(TimeProvider timeProvider, TimeSpan pingGrace, CancellationToken monitorToken)
    {
        using var pingTimeoutCts = new CancellationTokenSource(pingGrace, timeProvider);
        using var pingCts = CancellationTokenSource.CreateLinkedTokenSource(monitorToken, pingTimeoutCts.Token);
        try
        {
            await SendTextAsync(BroadcastProtocol.Ping(), pingCts.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (!monitorToken.IsCancellationRequested && pingTimeoutCts.IsCancellationRequested)
        {
            return false;
        }
    }

    internal bool EnqueueText(string payload, bool isProtected = false, string? subscriptionSucceededChannel = null,
        string? localPresenceDeltaChannel = null, string? presenceDeltaUserId = null, string? remotePresenceDeltaChannel = null) =>
        Volatile.Read(ref disposed) == 0 && Socket.State == WebSocketState.Open
        && outbound.TryEnqueue(payload, isProtected, subscriptionSucceededChannel, localPresenceDeltaChannel, presenceDeltaUserId, remotePresenceDeltaChannel);

    internal bool EnqueuePresenceSnapshot(string channelName, long generation) =>
        Volatile.Read(ref disposed) == 0 && Socket.State == WebSocketState.Open && outbound.TryEnqueuePresenceSnapshot(channelName, generation);

    internal void CompleteOutbound() => outbound.Complete();

    internal async Task RunSendLoopAsync(
        CancellationToken cancellationToken, Func<string, long, string?>? buildPresenceSnapshot = null, Action<string, Exception>? onSnapshotBuildFailed = null)
    {
        Volatile.Write(ref sendLoopStarted, 1);
        try
        {
            while (await outbound.DequeueItemAsync(cancellationToken).ConfigureAwait(false) is { } item)
            {
                try
                {
                    if (Volatile.Read(ref disposed) != 0 || Socket.State != WebSocketState.Open)
                        break;
                    if (!TryResolvePayload(item, buildPresenceSnapshot, onSnapshotBuildFailed, out var payload))
                        break;
                    if (payload is not null)
                        await SendTextAsync(payload, cancellationToken).ConfigureAwait(false);
                }
                finally { outbound.CompleteInFlight(); }
            }
        }
        catch (OperationCanceledException) { }
        finally { outboundDrained.TrySetResult(); }
    }

    private static bool TryResolvePayload(
        BroadcastOutboundQueue.DequeuedItem item, Func<string, long, string?>? buildPresenceSnapshot, Action<string, Exception>? onSnapshotBuildFailed, out string? payload)
    {
        if (item.Payload is not null) { payload = item.Payload; return true; }
        try { payload = buildPresenceSnapshot?.Invoke(item.PresenceSnapshotChannel!, item.PresenceSnapshotGeneration); return true; }
        catch (Exception error) when (error is not OutOfMemoryException) { payload = null; onSnapshotBuildFailed?.Invoke(item.PresenceSnapshotChannel!, error); return false; }
    }

    internal Task SendTextAsync(string payload, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref disposed) != 0)
            return Task.CompletedTask;

        var bytes = Encoding.UTF8.GetBytes(payload);
        return RunLockedAsync(async token =>
        {
            if (Socket.State != WebSocketState.Open)
                return;
            await Socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, token).ConfigureAwait(false);
        }, cancellationToken);
    }

    internal Task SendAndCloseAsync(string? payload, WebSocketCloseStatus status, string description, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref disposed) != 0)
            return Task.CompletedTask;
        var bytes = payload is not null ? Encoding.UTF8.GetBytes(payload) : null;
        return RunLockedAsync(async token =>
        {
            if (Socket.State == WebSocketState.Open)
            {
                if (bytes is not null)
                    await Socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, token).ConfigureAwait(false);
                await Socket.CloseOutputAsync(status, description, token).ConfigureAwait(false);
            }
            else if (Socket.State == WebSocketState.CloseReceived)
                await Socket.CloseAsync(status, description, token).ConfigureAwait(false);
        }, cancellationToken, abortOnCancel: true);
    }

    internal Task CloseQuietlyAsync(WebSocketCloseStatus status, string description, CancellationToken cancellationToken) =>
        Volatile.Read(ref disposed) != 0
            ? Task.CompletedTask
            : RunLockedAsync(async token =>
            {
                if (Socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                    await Socket.CloseAsync(status, description, token).ConfigureAwait(false);
            }, cancellationToken, abortOnCancel: true);

    internal async Task InitiateServerCloseAsync(
        WebSocketCloseStatus status, string description, string? errorPayload,
        Task receiveCompleted, Func<Task> cancelReceive, CancellationToken receiveToken)
    {
        CompleteOutbound();
        using (var sendCloseCts = new CancellationTokenSource(CloseHandshakeTimeout))
            await SendAndCloseAsync(errorPayload, status, description, sendCloseCts.Token).ConfigureAwait(false);
        if (receiveCompleted.IsCompleted)
            return;
        using var drainCts = CancellationTokenSource.CreateLinkedTokenSource(receiveToken);
        var completed = await Task.WhenAny(receiveCompleted, Task.Delay(CloseHandshakeTimeout, drainCts.Token)).ConfigureAwait(false);
        await drainCts.CancelAsync().ConfigureAwait(false);
        if (completed != receiveCompleted)
        {
            AbortQuietly();
            await cancelReceive().ConfigureAwait(false);
        }
    }

    internal void AbortQuietly()
    {
        try { Socket.Abort(); }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or InvalidOperationException) { }
    }

    internal async Task<(bool Closed, string? Text)> ReceiveTextFrameAsync(
        byte[] buffer, MemoryStream stream, int maxMessageBytes, CancellationToken cancellationToken)
    {
        stream.SetLength(0);
        WebSocketReceiveResult result;
        do
        {
            result = await Socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                await CloseQuietlyAsync(WebSocketCloseStatus.NormalClosure, "Closed", cancellationToken).ConfigureAwait(false);
                return (true, null);
            }
            if (stream.Length + result.Count > maxMessageBytes)
            {
                stream.SetLength(0);
                CompleteOutbound();
                using (var sendCloseCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    sendCloseCts.CancelAfter(CloseHandshakeTimeout);
                    if (Volatile.Read(ref sendLoopStarted) != 0)
                        await Task.WhenAny(outboundDrained.Task, Task.Delay(Timeout.InfiniteTimeSpan, sendCloseCts.Token)).ConfigureAwait(false);
                    await SendAndCloseAsync(BroadcastProtocol.Error("Payload exceeds maximum allowed size.", 4301),
                        BroadcastProtocol.ClosePayloadTooLarge, "Message too big", sendCloseCts.Token).ConfigureAwait(false);
                }
                await DrainAfterServerCloseAsync(buffer, cancellationToken).ConfigureAwait(false);
                return (true, null);
            }
            await stream.WriteAsync(buffer.AsMemory(0, result.Count), cancellationToken).ConfigureAwait(false);
        }
        while (!result.EndOfMessage);

        return result.MessageType == WebSocketMessageType.Text
            ? (false, Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length))
            : (false, null);
    }

    internal static string GenerateSocketId() =>
        $"{RandomNumberGenerator.GetInt32(100_000, 999_999)}.{RandomNumberGenerator.GetInt32(1_000_000, 9_999_999)}";

    internal static async Task SendAndCloseUnregisteredAsync(
        WebSocket socket, string? message, WebSocketCloseStatus status, string description, CancellationToken cancellationToken)
    {
        try
        {
            if (socket.State == WebSocketState.Open)
            {
                if (message is not null)
                    await socket.SendAsync(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text, endOfMessage: true, cancellationToken).ConfigureAwait(false);
                await socket.CloseOutputAsync(status, description, cancellationToken).ConfigureAwait(false);
                return;
            }
            if (socket.State == WebSocketState.CloseReceived)
                await socket.CloseAsync(status, description, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
        {
            // Client disconnected or timed out before close handshake completed.
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;
        CompleteOutbound();
        sendLock.Dispose();
    }

    private async Task DrainAfterServerCloseAsync(byte[] buffer, CancellationToken cancellationToken)
    {
        if (Socket.State is not (WebSocketState.Open or WebSocketState.CloseSent))
            return;

        using var drainCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        drainCts.CancelAfter(CloseHandshakeTimeout);
        try
        {
            while (Socket.State is WebSocketState.Open or WebSocketState.CloseSent)
            {
                var result = await Socket.ReceiveAsync(buffer, drainCts.Token).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                    return;
            }
        }
        catch (OperationCanceledException)
        {
            AbortQuietly();
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or InvalidOperationException)
        {
            // Client disconnected while draining.
        }
    }

    private async Task RunLockedAsync(
        Func<CancellationToken, Task> action,
        CancellationToken cancellationToken,
        bool abortOnCancel = false)
    {
        var acquired = false;
        try
        {
            await sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            acquired = true;
            if (Volatile.Read(ref disposed) != 0)
                return;
            await action(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (abortOnCancel)
        {
            AbortQuietly();
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or InvalidOperationException)
        {
            // Ignore send/close failures on closing, aborted, or disposed sockets.
        }
        finally
        {
            if (acquired)
            {
                try
                {
                    sendLock.Release();
                }
                catch (ObjectDisposedException)
                {
                    // Connection was disposed concurrently after lock acquisition.
                }
            }
        }
    }
}
