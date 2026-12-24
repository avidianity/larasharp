using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;

namespace Larasharp.Tests.Support.Broadcasting;

internal sealed class BroadcastTestWebSocket(Func<string, Task>? onSend = null, bool completeIncomingOnCloseOutput = false, bool recordSent = true) : WebSocket
{
    private readonly System.Threading.Channels.Channel<string?> incoming = System.Threading.Channels.Channel.CreateUnbounded<string?>();
    private readonly ConcurrentQueue<string> sent = new();
    private readonly TaskCompletionSource aborted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private WebSocketState state = WebSocketState.Open;

    public IReadOnlyList<string> SentFrames => [.. sent];
    public WebSocketCloseStatus? LastCloseStatus { get; private set; }
    public override WebSocketCloseStatus? CloseStatus => LastCloseStatus;
    public override string? CloseStatusDescription => null;
    public override WebSocketState State => state;
    public override string? SubProtocol => null;

    public void EnqueueIncoming(string message) => incoming.Writer.TryWrite(message);

    public void AbortWithWebSocketException()
    {
        state = WebSocketState.Aborted;
        aborted.TrySetResult();
        incoming.Writer.TryWrite(null);
    }

    public override void Abort() => AbortWithWebSocketException();

    public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
    {
        LastCloseStatus = closeStatus;
        state = WebSocketState.Closed;
        incoming.Writer.TryComplete();
        return Task.CompletedTask;
    }

    public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
    {
        LastCloseStatus = closeStatus;
        state = WebSocketState.CloseSent;
        if (completeIncomingOnCloseOutput)
            incoming.Writer.TryComplete();
        return Task.CompletedTask;
    }

    public override void Dispose() => incoming.Writer.TryComplete();

    public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
    {
        if (!await incoming.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            return new WebSocketReceiveResult(0, WebSocketMessageType.Close, endOfMessage: true, LastCloseStatus ?? WebSocketCloseStatus.NormalClosure, "Closed");

        var message = await incoming.Reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new WebSocketException(WebSocketError.ConnectionClosedPrematurely, "Aborted.");
        var count = Encoding.UTF8.GetBytes(message, buffer.AsSpan());
        return new WebSocketReceiveResult(count, WebSocketMessageType.Text, endOfMessage: true);
    }

    public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
    {
        if (!recordSent && onSend is null)
            return Task.CompletedTask;
        var text = Encoding.UTF8.GetString(buffer.Array!, buffer.Offset, buffer.Count);
        if (recordSent)
            sent.Enqueue(text);
        if (onSend is null)
            return Task.CompletedTask;
        return AwaitSendOrAbortAsync(onSend(text), cancellationToken);
    }

    private async Task AwaitSendOrAbortAsync(Task sendTask, CancellationToken cancellationToken)
    {
        if (sendTask.IsCompleted)
        {
            await sendTask.ConfigureAwait(false);
            return;
        }
        var completed = await Task.WhenAny(sendTask, aborted.Task, Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken)).ConfigureAwait(false);
        if (completed == sendTask)
        {
            await sendTask.ConfigureAwait(false);
            return;
        }
        if (completed == aborted.Task)
            throw new WebSocketException(WebSocketError.ConnectionClosedPrematurely, "Aborted.");
        cancellationToken.ThrowIfCancellationRequested();
    }
}
