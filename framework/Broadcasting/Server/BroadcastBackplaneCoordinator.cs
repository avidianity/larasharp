using Larasharp.Framework.Foundation.Isolation;
using Larasharp.Framework.Broadcasting.Contracts;

namespace Larasharp.Framework.Broadcasting.Server;

internal sealed class BroadcastBackplaneCoordinator : IAsyncDisposable
{
    private static readonly TimeSpan SubscribeTimeout = TimeSpan.FromSeconds(2), PublishTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan UnsubscribeTimeout = TimeSpan.FromSeconds(1), InitialRetryDelay = TimeSpan.FromSeconds(1), MaxRetryDelay = TimeSpan.FromSeconds(30);

    private readonly IBroadcastBackplane? backplane;
    private readonly Func<BroadcastBackplaneMessage, Task> onMessage;
    private readonly Func<bool> hasConnectedClients;
    private readonly TimeProvider timeProvider;
    private readonly ILogger? logger;
    private readonly string nodeId;
    private readonly Lock subscribeGate = new();
    private readonly (CancellationTokenSource Source, CancellationToken Token) subscribeShutdown = BroadcastPresenceSync.CreateShutdown();
    private readonly BroadcastPresenceSync? presenceSync;
    private readonly BroadcastWhisperPublisher? whisperPublisher;
    private Task? pendingSubscribe, retryLoopTask;
    private IAsyncDisposable? subscription;
    private bool hadSubscribeFailure, retryLoopActive;
    private long retryLoopGeneration;
    private int disposed;

    internal bool HasBackplane => backplane is not null;
    internal string NodeId => nodeId;

    internal BroadcastBackplaneCoordinator(
        IBroadcastBackplane? backplane,
        Func<BroadcastBackplaneMessage, Task> onMessage,
        ILogger? logger,
        Func<bool>? hasConnectedClients = null,
        TimeProvider? timeProvider = null,
        Func<int, int, (bool HasBatch, long Seq, List<BroadcastPresenceProtocol.DeltaEntry> Batch)>? takeDeltaBatch = null,
        Func<(long Seq, List<BroadcastPresenceProtocol.SnapshotEntry> Members)>? captureLocalSnapshot = null,
        Func<long>? getLocalSequence = null,
        Action? expireDeadPeers = null,
        int maxSnapshotPartBytes = BroadcastPresenceProtocol.MaxSnapshotPartBytes,
        string? nodeId = null)
    {
        this.backplane = backplane;
        this.onMessage = onMessage;
        this.logger = logger;
        this.nodeId = nodeId ?? Guid.NewGuid().ToString("N");
        this.hasConnectedClients = hasConnectedClients ?? (static () => true);
        this.timeProvider = timeProvider ?? TimeProvider.System;
        if (backplane is not null)
        {
            if (takeDeltaBatch is not null && captureLocalSnapshot is not null && getLocalSequence is not null && expireDeadPeers is not null)
            {
                presenceSync = new BroadcastPresenceSync(
                    this.nodeId, PublishDirectAsync, takeDeltaBatch, captureLocalSnapshot, getLocalSequence, expireDeadPeers,
                    (eventName, error) => BroadcastServerLog.LogPublishFailed(logger, eventName, error), this.timeProvider,
                    maxSnapshotPartBytes, eventName => BroadcastServerLog.LogPublishTimedOut(logger, eventName));
            }
            whisperPublisher = new BroadcastWhisperPublisher(
                StartAndPublishAsync,
                (eventName, count) => BroadcastServerLog.LogWhisperPublishDropped(logger, eventName, count),
                (eventName, error) => BroadcastServerLog.LogPublishFailed(logger, eventName, error));
        }
    }

    internal async Task StartAsync(CancellationToken cancellationToken, bool forceAttempt = false)
    {
        if (backplane is null || Volatile.Read(ref subscription) is not null || Volatile.Read(ref disposed) != 0)
            return;

        cancellationToken.ThrowIfCancellationRequested();
        if (TryGetOrStartSubscribeTask(forceAttempt) is not { } task)
            return;

        using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        waitCts.CancelAfter(SubscribeTimeout);
        var completed = await Task.WhenAny(task, Task.Delay(Timeout.InfiniteTimeSpan, waitCts.Token)).ConfigureAwait(false);
        if (completed == task)
        {
            await task.ConfigureAwait(false);
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        BroadcastServerLog.LogSubscribeTimedOut(logger);
    }

    internal void NotifyLocalPresenceChanged() => presenceSync?.NotifyDirty();

    internal void RequestPeerSync(string targetNodeId) => presenceSync?.RequestPeerSync(targetNodeId);

    internal void OnSyncRequestReceived(string? targetNodeId) => presenceSync?.OnSyncRequestReceived(targetNodeId);

    internal bool TryEnqueueWhisperPublish(string channelName, string eventName, string dataJson, string socketId, string? userId)
    {
        if (whisperPublisher is null || Volatile.Read(ref disposed) != 0)
            return true;

        var envelope = new BroadcastBackplaneMessage(nodeId, [channelName], eventName, dataJson, socketId) { UserId = userId };
        return whisperPublisher.TryEnqueue(envelope);
    }

    internal async Task PublishAsync(
        IReadOnlyList<string> channels, string eventName, string dataJson, string? socketId, string? userId, CancellationToken cancellationToken)
    {
        if (backplane is null || Volatile.Read(ref disposed) != 0)
            return;

        var envelope = new BroadcastBackplaneMessage(nodeId, [.. channels], eventName, dataJson, socketId) { UserId = userId };
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, subscribeShutdown.Token);
            timeoutCts.CancelAfter(PublishTimeout);
            var publishTask = backplane.PublishAsync(envelope, timeoutCts.Token);
            var completed = await Task.WhenAny(publishTask, Task.Delay(Timeout.InfiniteTimeSpan, timeoutCts.Token)).ConfigureAwait(false);
            if (completed != publishTask)
            {
                BroadcastPresenceSync.ObserveFaultedTask(publishTask);
                cancellationToken.ThrowIfCancellationRequested();
                throw new TimeoutException($"Timed out publishing broadcast event [{eventName}] to backplane.");
            }
            await publishTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            BroadcastServerLog.LogPublishFailed(logger, eventName, error);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;

        var presenceDispose = presenceSync?.DisposeAsync().AsTask() ?? Task.CompletedTask;
        var whisperDispose = whisperPublisher?.DisposeAsync().AsTask() ?? Task.CompletedTask;
        await Task.WhenAll(presenceDispose, whisperDispose).ConfigureAwait(false);
        await DisposeSubscriptionAsync().ConfigureAwait(false);
    }

    private Task PublishDirectAsync(BroadcastBackplaneMessage envelope, CancellationToken cancellationToken) =>
        backplane!.PublishAsync(envelope, cancellationToken);

    private async Task StartAndPublishAsync(BroadcastBackplaneMessage envelope, CancellationToken cancellationToken)
    {
        await StartAsync(cancellationToken).ConfigureAwait(false);
        await backplane!.PublishAsync(envelope, cancellationToken).ConfigureAwait(false);
    }

    private Task? TryGetOrStartSubscribeTask(bool forceAttempt)
    {
        lock (subscribeGate)
        {
            if (subscription is not null || Volatile.Read(ref disposed) != 0 || (!forceAttempt && retryLoopActive))
                return null;
            if (pendingSubscribe is null || pendingSubscribe.IsCompleted)
                pendingSubscribe = DetachedFlow.Run(SubscribeOnceAsync);
            return pendingSubscribe;
        }
    }

    private async Task SubscribeOnceAsync()
    {
        using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(subscribeShutdown.Token);
        attemptCts.CancelAfter(SubscribeTimeout);
        try
        {
            var subscribeTask = backplane!.SubscribeAsync(HandleIncomingAsync, attemptCts.Token);
            var completed = await Task.WhenAny(subscribeTask, Task.Delay(Timeout.InfiniteTimeSpan, attemptCts.Token)).ConfigureAwait(false);
            if (completed != subscribeTask)
            {
                ObserveLateSubscribe(subscribeTask);
                BroadcastServerLog.LogSubscribeTimedOut(logger);
                ScheduleRetryAfterFailure();
                return;
            }
            var sub = await subscribeTask.ConfigureAwait(false);
            await AttachOrDisposeSubscriptionAsync(sub).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (Volatile.Read(ref disposed) != 0) { }
        catch (OperationCanceledException) when (attemptCts.IsCancellationRequested)
        {
            BroadcastServerLog.LogSubscribeTimedOut(logger);
            ScheduleRetryAfterFailure();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            BroadcastServerLog.LogSubscribeFailed(logger, error);
            ScheduleRetryAfterFailure();
        }
    }

    private void ScheduleRetryAfterFailure()
    {
        lock (subscribeGate)
        {
            if (Volatile.Read(ref disposed) != 0 || subscription is not null)
                return;
            hadSubscribeFailure = true;
            if (!retryLoopActive)
            {
                retryLoopActive = true;
                var generation = ++retryLoopGeneration;
                retryLoopTask = DetachedFlow.Run(() => RunSubscribeRetryLoopAsync(generation));
            }
        }
    }

    private async Task RunSubscribeRetryLoopAsync(long generation)
    {
        var delay = InitialRetryDelay;
        try
        {
            while (Volatile.Read(ref disposed) == 0 && Volatile.Read(ref subscription) is null)
            {
                await Task.Delay(delay, timeProvider, subscribeShutdown.Token).ConfigureAwait(false);
                if (TryStartRetryAttempt(generation) is not { } attempt)
                    return;
                await attempt.ConfigureAwait(false);
                delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaxRetryDelay.Ticks));
            }
        }
        catch (OperationCanceledException)
        {
            // Coordinator disposed.
        }
        finally
        {
            lock (subscribeGate)
            {
                if (retryLoopGeneration == generation)
                    retryLoopActive = false;
            }
        }
    }

    private Task? TryStartRetryAttempt(long generation)
    {
        lock (subscribeGate)
        {
            if (Volatile.Read(ref disposed) != 0 || subscription is not null || !hasConnectedClients())
            {
                if (retryLoopGeneration == generation)
                    retryLoopActive = false;
                return null;
            }
            if (pendingSubscribe is null || pendingSubscribe.IsCompleted)
                pendingSubscribe = DetachedFlow.Run(SubscribeOnceAsync);
            return pendingSubscribe;
        }
    }

    private void ObserveLateSubscribe(Task<IAsyncDisposable> subscribeTask) =>
        _ = subscribeTask.ContinueWith(
            static (completed, state) =>
            {
                if (completed.IsFaulted)
                    _ = completed.Exception;
                else if (completed.IsCompletedSuccessfully)
                    _ = ((BroadcastBackplaneCoordinator)state!).AttachOrDisposeSubscriptionAsync(completed.Result);
            },
            this, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    private async Task AttachOrDisposeSubscriptionAsync(IAsyncDisposable sub)
    {
        var shouldDispose = false;
        var recovered = false;
        lock (subscribeGate)
        {
            if (Volatile.Read(ref disposed) != 0 || subscription is not null)
                shouldDispose = true;
            else
            {
                subscription = sub;
                recovered = hadSubscribeFailure;
                hadSubscribeFailure = false;
            }
        }
        if (shouldDispose)
        {
            await DisposeSubSafelyAsync(sub).ConfigureAwait(false);
            return;
        }
        if (recovered)
            BroadcastServerLog.LogSubscribeRecovered(logger);
        presenceSync?.OnSubscriptionReady();
    }

    private async Task DisposeSubscriptionAsync()
    {
        await subscribeShutdown.Source.CancelAsync().ConfigureAwait(false);
        IAsyncDisposable? activeSub;
        Task? pending, retry;
        lock (subscribeGate)
            (activeSub, subscription, pending, retry) = (subscription, null, pendingSubscribe, retryLoopTask);
        var drained = await BroadcastPresenceSync.WaitForLoopsAsync(pending, retry).ConfigureAwait(false);
        if (activeSub is not null)
            await DisposeSubSafelyAsync(activeSub).ConfigureAwait(false);
        if (drained)
            subscribeShutdown.Source.Dispose();
    }

    private async Task DisposeSubSafelyAsync(IAsyncDisposable sub)
    {
        try
        {
            var disposeTask = sub.DisposeAsync().AsTask();
            using var timeoutCts = new CancellationTokenSource(UnsubscribeTimeout);
            var completed = await Task.WhenAny(disposeTask, Task.Delay(Timeout.InfiniteTimeSpan, timeoutCts.Token)).ConfigureAwait(false);
            if (completed != disposeTask)
                BroadcastPresenceSync.ObserveFaultedTask(disposeTask);
            else
                await disposeTask.ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            BroadcastServerLog.LogUnsubscribeFailed(logger, error);
        }
    }

    private Task HandleIncomingAsync(BroadcastBackplaneMessage message) =>
        string.Equals(message.OriginNodeId, nodeId, StringComparison.Ordinal) ? Task.CompletedTask : onMessage(message);
}
