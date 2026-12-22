using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;

namespace Larasharp.Framework.Broadcasting.Server;

internal sealed class BroadcastClientConnection(string socketId, WebSocket socket) : IDisposable
{
    private const int OutboundQueueCapacity = 256;

    private readonly SemaphoreSlim sendLock = new(1, 1);
    private readonly Channel<string> outbound = System.Threading.Channels.Channel.CreateBounded<string>(
        new BoundedChannelOptions(OutboundQueueCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest,
        });
    private int disposed;
    private long lastActivityTimestamp;

    internal string SocketId { get; } = socketId;
    internal WebSocket Socket { get; } = socket;
    internal ConcurrentDictionary<string, PresenceMember?> Channels { get; } = new(StringComparer.Ordinal);

    internal void Touch(TimeProvider timeProvider) =>
        Volatile.Write(ref lastActivityTimestamp, timeProvider.GetTimestamp());

    internal TimeSpan GetIdleTime(TimeProvider timeProvider) =>
        timeProvider.GetElapsedTime(Volatile.Read(ref lastActivityTimestamp));

    internal async Task RunIdleMonitorAsync(
        TimeProvider timeProvider,
        TimeSpan activityTimeout,
        TimeSpan pingInterval,
        Func<Task> onIdleTimeout,
        CancellationToken monitorToken)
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

                await SendTextAsync(BroadcastProtocol.Ping(), monitorToken).ConfigureAwait(false);
                await Task.Delay(pingGrace, timeProvider, monitorToken).ConfigureAwait(false);
                if (GetIdleTime(timeProvider) < activityTimeout)
                    continue;

                await SendAndCloseAsync(
                    BroadcastProtocol.Error("Connection timed out due to inactivity.", 4201),
                    WebSocketCloseStatus.NormalClosure,
                    "Activity timeout",
                    monitorToken).ConfigureAwait(false);
                await onIdleTimeout().ConfigureAwait(false);
                return;
            }
        }
        catch (OperationCanceledException)
        {
            // Connection closed or cancelled.
        }
    }

    internal void EnqueueText(string payload)
    {
        if (Volatile.Read(ref disposed) != 0 || Socket.State != WebSocketState.Open)
            return;
        outbound.Writer.TryWrite(payload);
    }

    internal void CompleteOutbound() => outbound.Writer.TryComplete();

    internal async Task RunSendLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var payload in outbound.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                if (Volatile.Read(ref disposed) != 0 || Socket.State != WebSocketState.Open)
                    break;
                await SendTextAsync(payload, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Connection shutdown or request cancellation.
        }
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

    internal Task SendAndCloseAsync(
        string payload,
        WebSocketCloseStatus status,
        string description,
        CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref disposed) != 0)
            return Task.CompletedTask;

        var bytes = Encoding.UTF8.GetBytes(payload);
        return RunLockedAsync(async token =>
        {
            if (Socket.State == WebSocketState.Open)
            {
                await Socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, token).ConfigureAwait(false);
                await Socket.CloseOutputAsync(status, description, token).ConfigureAwait(false);
                return;
            }
            if (Socket.State == WebSocketState.CloseReceived)
                await Socket.CloseAsync(status, description, token).ConfigureAwait(false);
        }, cancellationToken);
    }

    internal Task CloseQuietlyAsync(WebSocketCloseStatus status, string description, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref disposed) != 0)
            return Task.CompletedTask;

        return RunLockedAsync(async token =>
        {
            if (Socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                await Socket.CloseAsync(status, description, token).ConfigureAwait(false);
        }, cancellationToken);
    }

    internal async Task<(bool Closed, string? Text)> ReceiveTextFrameAsync(
        byte[] buffer,
        MemoryStream stream,
        int maxMessageBytes,
        CancellationToken cancellationToken)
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
                await SendAndCloseAsync(BroadcastProtocol.Error("Payload exceeds maximum allowed size.", 4301),
                    WebSocketCloseStatus.MessageTooBig, "Message too big", cancellationToken).ConfigureAwait(false);
                return (true, null);
            }
            await stream.WriteAsync(buffer.AsMemory(0, result.Count), cancellationToken).ConfigureAwait(false);
        }
        while (!result.EndOfMessage);

        return result.MessageType == WebSocketMessageType.Text
            ? (false, Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length))
            : (false, null);
    }

    internal static string GenerateSocketId()
    {
        var first = RandomNumberGenerator.GetInt32(100_000, 999_999);
        var second = RandomNumberGenerator.GetInt32(1_000_000, 9_999_999);
        return $"{first}.{second}";
    }

    internal static async Task SendAndCloseUnregisteredAsync(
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

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;
        outbound.Writer.TryComplete();
        sendLock.Dispose();
    }

    private async Task RunLockedAsync(Func<CancellationToken, Task> action, CancellationToken cancellationToken)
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
