using Larasharp.Framework.Broadcasting.Contracts;

namespace Larasharp.Framework.Broadcasting.Server;

internal sealed class BroadcastBackplaneCoordinator : IAsyncDisposable
{
    private static readonly TimeSpan SubscribeTimeout = TimeSpan.FromSeconds(2), PublishTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan UnsubscribeTimeout = TimeSpan.FromSeconds(1), InitialRetryDelay = TimeSpan.FromSeconds(1), MaxRetryDelay = TimeSpan.FromSeconds(30);

    private readonly IBroadcastBackplane? backplane;

    internal bool HasBackplane => backplane is not null;
    private readonly Func<BroadcastBackplaneMessage, Task> onMessage;
    private readonly Func<bool> hasConnectedClients;
    private readonly TimeProvider timeProvider;
    private readonly ILogger? logger;
    private readonly string nodeId = Guid.NewGuid().ToString("N");
    private readonly Lock subscribeGate = new();
    private readonly CancellationTokenSource subscribeShutdownCts = new();
    private readonly BroadcastPresencePublisher? presencePublisher;
    private readonly BroadcastWhisperPublisher? whisperPublisher;
    private Task? pendingSubscribe, retryLoopTask;
    private IAsyncDisposable? subscription;
    private bool hadSubscribeFailure, retryLoopActive;
    private long retryLoopGeneration;
    private int disposed;

    internal BroadcastBackplaneCoordinator(
        IBroadcastBackplane? backplane,
        Func<BroadcastBackplaneMessage, Task> onMessage,
        ILogger? logger,
        Func<bool>? hasConnectedClients = null,
        TimeProvider? timeProvider = null,
        int maxPendingPresenceChanges = BroadcastPresencePublisher.DefaultMaxPendingChanges)
    {
        this.backplane = backplane;
        this.onMessage = onMessage;
        this.logger = logger;
        this.hasConnectedClients = hasConnectedClients ?? (static () => true);
        this.timeProvider = timeProvider ?? TimeProvider.System;
        if (backplane is not null)
        {
            presencePublisher = new BroadcastPresencePublisher(
                StartAndPublishAsync,
                (eventName, count) => BroadcastServerLog.LogPresencePublishDropped(logger, eventName, count),
                (eventName, error) => BroadcastServerLog.LogPublishFailed(logger, eventName, error),
                remaining => BroadcastServerLog.LogPresenceFlushTimedOut(logger, remaining),
                maxPendingChanges: maxPendingPresenceChanges);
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

    private Task? TryGetOrStartSubscribeTask(bool forceAttempt)
    {
        lock (subscribeGate)
        {
            if (subscription is not null || Volatile.Read(ref disposed) != 0 || (!forceAttempt && retryLoopActive))
                return null;
            if (pendingSubscribe is null || pendingSubscribe.IsCompleted)
                pendingSubscribe = SubscribeOnceAsync();
            return pendingSubscribe;
        }
    }

    internal bool TryEnqueuePresencePublish(
        string channelName, string userId, string eventName, string dataJson, string socketId, string? memberInfoKey = null)
    {
        if (presencePublisher is null || Volatile.Read(ref disposed) != 0)
            return true;

        var isAdded = string.Equals(eventName, "pusher_internal:member_added", StringComparison.Ordinal);
        var envelope = new BroadcastBackplaneMessage(nodeId, [channelName], eventName, dataJson, socketId);
        return presencePublisher.TryEnqueue(channelName, userId, envelope, isAdded, memberInfoKey);
    }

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

        await StartAsync(cancellationToken).ConfigureAwait(false);
        var envelope = new BroadcastBackplaneMessage(nodeId, [.. channels], eventName, dataJson, socketId) { UserId = userId };
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, subscribeShutdownCts.Token);
            timeoutCts.CancelAfter(PublishTimeout);
            var publishTask = backplane.PublishAsync(envelope, timeoutCts.Token);
            var completed = await Task.WhenAny(publishTask, Task.Delay(Timeout.InfiniteTimeSpan, timeoutCts.Token)).ConfigureAwait(false);
            if (completed != publishTask)
            {
                BroadcastPresencePublisher.ObserveFaultedTask(publishTask);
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

        var presenceDispose = presencePublisher?.DisposeAsync().AsTask() ?? Task.CompletedTask;
        var whisperDispose = whisperPublisher?.DisposeAsync().AsTask() ?? Task.CompletedTask;
        await Task.WhenAll(presenceDispose, whisperDispose).ConfigureAwait(false);
        await DisposeSubscriptionAsync().ConfigureAwait(false);
    }

    private async Task StartAndPublishAsync(BroadcastBackplaneMessage envelope, CancellationToken cancellationToken)
    {
        await StartAsync(cancellationToken).ConfigureAwait(false);
        await backplane!.PublishAsync(envelope, cancellationToken).ConfigureAwait(false);
    }

    private async Task SubscribeOnceAsync()
    {
        using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(subscribeShutdownCts.Token);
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
                retryLoopTask = Task.Run(() => RunSubscribeRetryLoopAsync(generation));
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
                await Task.Delay(delay, timeProvider, subscribeShutdownCts.Token).ConfigureAwait(false);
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
                pendingSubscribe = SubscribeOnceAsync();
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
            await DisposeSubSafelyAsync(sub).ConfigureAwait(false);
        else if (recovered)
            BroadcastServerLog.LogSubscribeRecovered(logger);
    }

    private async Task DisposeSubscriptionAsync()
    {
        await subscribeShutdownCts.CancelAsync().ConfigureAwait(false);
        IAsyncDisposable? activeSub;
        Task? retry;
        lock (subscribeGate)
        {
            activeSub = subscription;
            subscription = null;
            retry = retryLoopTask;
        }
        if (retry is not null)
            await retry.ConfigureAwait(false);
        if (activeSub is not null)
            await DisposeSubSafelyAsync(activeSub).ConfigureAwait(false);
        subscribeShutdownCts.Dispose();
    }

    private async Task DisposeSubSafelyAsync(IAsyncDisposable sub)
    {
        try
        {
            var disposeTask = sub.DisposeAsync().AsTask();
            using var timeoutCts = new CancellationTokenSource(UnsubscribeTimeout);
            var completed = await Task.WhenAny(disposeTask, Task.Delay(Timeout.InfiniteTimeSpan, timeoutCts.Token)).ConfigureAwait(false);
            if (completed != disposeTask)
                BroadcastPresencePublisher.ObserveFaultedTask(disposeTask);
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
