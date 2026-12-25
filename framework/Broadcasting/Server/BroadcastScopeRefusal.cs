using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using System.Net.WebSockets;

namespace Larasharp.Framework.Broadcasting.Server;

/// <summary>Accepts a socket only to close it with a code, because Pusher clients cannot read the status of a refused handshake and stop retrying.</summary>
internal sealed class BroadcastScopeRefusal : IScopeRefusal
{
    public async Task<bool> TryRefuseAsync(HttpContext context, ScopeState state)
    {
        if (!context.WebSockets.IsWebSocketRequest)
            return false;
        using var socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
        var (status, reason) = CloseOf(state);
        await BroadcastSocketRefusal.CloseAsync(
            socket, BroadcastProtocol.Error(reason + ".", (int)status), status, reason, context.RequestAborted).ConfigureAwait(false);
        return true;
    }

    internal static (WebSocketCloseStatus Status, string Reason) CloseOf(ScopeState state) => state switch
    {
        ScopeState.Ended => (BroadcastProtocol.CloseScopeEnded, "Application disabled"),
        ScopeState.Unknown => (BroadcastProtocol.CloseUnknownAppKey, "Application does not exist"),
        _ => (BroadcastProtocol.CloseScopeSuspended, "Temporarily unavailable"),
    };
}
