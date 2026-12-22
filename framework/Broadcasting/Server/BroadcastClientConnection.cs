using System.Collections.Concurrent;
using System.Net.WebSockets;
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

    internal string SocketId { get; } = socketId;
    internal WebSocket Socket { get; } = socket;
    internal ConcurrentDictionary<string, PresenceMember?> Channels { get; } = new(StringComparer.Ordinal);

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
