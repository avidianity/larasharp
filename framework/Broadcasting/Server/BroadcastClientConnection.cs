using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;

namespace Larasharp.Framework.Broadcasting.Server;

internal sealed class BroadcastClientConnection(string socketId, WebSocket socket) : IDisposable
{
    private readonly SemaphoreSlim sendLock = new(1, 1);
    private int disposed;

    internal string SocketId { get; } = socketId;
    internal WebSocket Socket { get; } = socket;
    internal ConcurrentDictionary<string, PresenceMember?> Channels { get; } = new(StringComparer.Ordinal);

    internal async Task SendTextAsync(string payload, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref disposed) != 0)
            return;

        var bytes = Encoding.UTF8.GetBytes(payload);
        var acquired = false;
        try
        {
            await sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            acquired = true;
            if (Volatile.Read(ref disposed) != 0 || Socket.State != WebSocketState.Open)
                return;
            await Socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException)
        {
            // Ignore send failures on closing or disposed sockets; receive loop performs cleanup.
        }
        finally
        {
            if (acquired)
                sendLock.Release();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;
        sendLock.Dispose();
    }
}
