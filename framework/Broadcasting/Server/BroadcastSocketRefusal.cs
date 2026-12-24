using Larasharp.Framework.Configuration;
using System.Net.WebSockets;
using System.Text;

namespace Larasharp.Framework.Broadcasting.Server;

/// <summary>Closes sockets that never become a client of the hub.</summary>
internal static class BroadcastSocketRefusal
{
    /// <summary>Closes a socket with a wrong application key or protocol version.</summary>
    internal static async Task<bool> TryRefuseAsync(
        WebSocket socket, WebSocketBroadcastOptions options, string appKey, string? protocolVersion, CancellationToken cancellationToken)
    {
        if (!string.Equals(appKey, options.Key, StringComparison.Ordinal))
        {
            await CloseAsync(socket, BroadcastProtocol.Error("Application key does not exist.", 4001),
                BroadcastProtocol.CloseUnknownAppKey, "Application does not exist", cancellationToken).ConfigureAwait(false);
            return true;
        }
        if (!BroadcastProtocol.IsSupportedProtocolVersion(protocolVersion))
        {
            await CloseAsync(socket, BroadcastProtocol.Error("Unsupported protocol version.", 4007),
                BroadcastProtocol.CloseUnsupportedProtocol, "Unsupported protocol version", cancellationToken).ConfigureAwait(false);
            return true;
        }

        return false;
    }

    internal static async Task CloseDuringShutdownAsync(WebSocket socket)
    {
        using var closeCts = new CancellationTokenSource(BroadcastClientConnection.CloseHandshakeTimeout);
        await CloseAsync(
            socket, message: null, BroadcastProtocol.CloseServerShutdown, "Server shutting down", closeCts.Token).ConfigureAwait(false);
    }

    internal static async Task CloseAsync(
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
}
