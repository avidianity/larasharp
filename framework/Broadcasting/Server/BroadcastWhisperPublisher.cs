namespace Larasharp.Framework.Broadcasting.Server;

internal sealed class BroadcastWhisperPublisher(
    Func<BroadcastBackplaneMessage, CancellationToken, Task> publishAsync,
    Action<string, long> onDropped,
    Action<string, Exception> onFailed,
    int maxConcurrency = BroadcastWhisperPublisher.DefaultMaxConcurrency,
    int maxPendingPerSender = BroadcastWhisperPublisher.DefaultMaxPendingPerSender,
    int maxPendingTotal = BroadcastWhisperPublisher.QueueCapacity) : IAsyncDisposable
{
    internal const int DefaultMaxConcurrency = 32;
    internal const int DefaultMaxPendingPerSender = 64;
    internal const int QueueCapacity = 4096;
    private static readonly TimeSpan PublishTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ShutdownWaitTimeout = TimeSpan.FromMilliseconds(250);

    private readonly Lock gate = new();
    private readonly Dictionary<string, SenderState> senders = new(StringComparer.Ordinal);
    private readonly Queue<string> readySenders = new();
    private readonly CancellationTokenSource shutdownCts = new();
    private TaskCompletionSource? drainWaiter;
    private int pendingCount, activeWorkers, disposed;
    private long droppedCount, lastLoggedDroppedCount;

    internal bool TryEnqueue(BroadcastBackplaneMessage message)
    {
        if (Volatile.Read(ref disposed) != 0)
            return true;

        var senderKey = message.SocketId ?? "";
        var (startWorker, accepted) = (false, true);
        long? logDropped = null;

        lock (gate)
        {
            if (Volatile.Read(ref disposed) != 0)
                return true;

            if (!TryEnqueueLocked(senderKey, message, out var state))
            {
                accepted = false;
                logDropped = RecordDropLocked();
            }
            else if (state is not null)
            {
                startWorker = TryScheduleSenderLocked(senderKey, state);
            }
        }

        if (startWorker)
            _ = Task.Run(RunWorkerAsync);
        if (logDropped is not null)
            onDropped(message.EventName, logDropped.Value);
        return accepted;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;

        Task? waitTask = null;
        long unloggedDrops;
        lock (gate)
        {
            readySenders.Clear();
            senders.Clear();
            pendingCount = 0;
            if (activeWorkers > 0)
            {
                drainWaiter ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                waitTask = drainWaiter.Task;
            }
            unloggedDrops = droppedCount > lastLoggedDroppedCount ? droppedCount : 0;
            lastLoggedDroppedCount = droppedCount;
        }

        await shutdownCts.CancelAsync().ConfigureAwait(false);
        var drained = true;
        if (waitTask is not null)
        {
            using var waitCts = new CancellationTokenSource(ShutdownWaitTimeout);
            var completed = await Task.WhenAny(waitTask, Task.Delay(Timeout.InfiniteTimeSpan, waitCts.Token)).ConfigureAwait(false);
            drained = completed == waitTask;
        }
        if (unloggedDrops > 0)
            onDropped("client-whisper", unloggedDrops);
        if (drained)
            shutdownCts.Dispose();
    }

    private bool TryEnqueueLocked(string senderKey, BroadcastBackplaneMessage message, out SenderState? state)
    {
        if (pendingCount >= maxPendingTotal)
        {
            state = null;
            return false;
        }
        if (senders.TryGetValue(senderKey, out state))
        {
            if (state.Messages.Count >= maxPendingPerSender)
                return false;
        }
        else
        {
            state = new SenderState();
            senders[senderKey] = state;
        }
        state.Messages.Enqueue(message);
        pendingCount++;
        return true;
    }

    private long? RecordDropLocked()
    {
        droppedCount++;
        if (droppedCount > 5 && droppedCount % 1000 != 0)
            return null;
        lastLoggedDroppedCount = droppedCount;
        return droppedCount;
    }

    private bool TryScheduleSenderLocked(string senderKey, SenderState state)
    {
        if (state.InFlight || state.Queued || state.Messages.Count == 0)
            return false;
        state.Queued = true;
        readySenders.Enqueue(senderKey);
        if (activeWorkers >= maxConcurrency)
            return false;
        activeWorkers++;
        return true;
    }

    private async Task RunWorkerAsync()
    {
        while (TryDequeueWork(out var senderKey, out var state, out var message))
        {
            await PublishBoundedAsync(message).ConfigureAwait(false);
            CompleteWork(senderKey, state);
        }
    }

    private bool TryDequeueWork(out string senderKey, out SenderState state, out BroadcastBackplaneMessage message)
    {
        lock (gate)
        {
            while (Volatile.Read(ref disposed) == 0 && readySenders.Count > 0)
            {
                senderKey = readySenders.Dequeue();
                if (!senders.TryGetValue(senderKey, out state!))
                    continue;
                state.Queued = false;
                if (state.InFlight)
                    continue;
                if (!state.Messages.TryDequeue(out message!))
                {
                    senders.Remove(senderKey);
                    continue;
                }
                state.InFlight = true;
                pendingCount--;
                return true;
            }
            activeWorkers--;
            if (activeWorkers == 0)
                drainWaiter?.TrySetResult();
            (senderKey, state, message) = ("", null!, null!);
            return false;
        }
    }

    private void CompleteWork(string senderKey, SenderState state)
    {
        lock (gate)
        {
            state.InFlight = false;
            if (Volatile.Read(ref disposed) != 0 || !senders.TryGetValue(senderKey, out var current)
                || !ReferenceEquals(current, state) || state.Queued)
                return;
            if (state.Messages.Count > 0)
            {
                state.Queued = true;
                readySenders.Enqueue(senderKey);
            }
            else
            {
                senders.Remove(senderKey);
            }
        }
    }

    private async Task PublishBoundedAsync(BroadcastBackplaneMessage envelope)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(shutdownCts.Token);
        timeoutCts.CancelAfter(PublishTimeout);
        try
        {
            var publishTask = publishAsync(envelope, timeoutCts.Token);
            var completed = await Task.WhenAny(publishTask, Task.Delay(Timeout.InfiniteTimeSpan, timeoutCts.Token)).ConfigureAwait(false);
            if (completed != publishTask)
            {
                BroadcastPresencePublisher.ObserveFaultedTask(publishTask);
                if (Volatile.Read(ref disposed) == 0)
                    onFailed(envelope.EventName, new TimeoutException($"Timed out publishing whisper event [{envelope.EventName}] to backplane."));
                return;
            }
            await publishTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (Volatile.Read(ref disposed) != 0)
        {
            // Publisher disposed.
        }
        catch (OperationCanceledException)
        {
            onFailed(envelope.EventName, new TimeoutException($"Timed out publishing whisper event [{envelope.EventName}] to backplane."));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            onFailed(envelope.EventName, error);
        }
    }

    private sealed class SenderState
    {
        internal readonly Queue<BroadcastBackplaneMessage> Messages = new();
        internal bool InFlight, Queued;
    }
}
