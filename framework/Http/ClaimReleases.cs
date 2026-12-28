using Larasharp.Framework.Foundation.Isolation;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Http;

/// <summary>Retries uncertain claims on the same driver, without using any request places.</summary>
internal sealed partial class ClaimReleases(ICacheDriver driver, ILogger? logger) : IAsyncDisposable
{
    private const int Capacity = 1024;
    private readonly Lock gate = new();
    private readonly Queue<Pending> pending = [];
    private readonly CancellationTokenSource shutdown = new();
    private Task? worker;
    private int adding;
    private bool stopped;
    private TaskCompletionSource? drained;
    private Task? stopping;

    internal void BeginAdd()
    {
        lock (gate)
            adding++;
    }

    internal void FinishAdd(CacheOperation? add, long started)
    {
        lock (gate)
        {
            adding--;
            if (stopped)
                return;
            if (add is null)
            {
                SignalIfDrained();
                return;
            }
            if (pending.Count < Capacity)
            {
                pending.Enqueue(new(new(add.Scope, add.Key, CacheVerb.Release, Expected: add.Value), started, add.Lifetime!.Value));
                worker ??= DetachedFlow.Run(DrainAsync);
                return;
            }
        }
        if (logger is not null)
            QueueFull(logger);
    }

    private void SignalIfDrained()
    {
        if (adding == 0 && pending.Count == 0)
            drained?.TrySetResult();
    }

    // The container may already have disposed the connection. Only a graceful host stop can drain the queue.
    public ValueTask DisposeAsync() => new(StopAsync(new CancellationToken(true)));

    internal Task StopAsync(CancellationToken cancellationToken)
    {
        lock (gate)
        {
            drained ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
            SignalIfDrained();
            return stopping ??= FinishAsync(drained.Task, cancellationToken);
        }
    }

    private async Task FinishAsync(Task empty, CancellationToken cancellationToken)
    {
        // A late Add and its release share the host's remaining time, up to ten seconds.
        var wait = empty.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        await wait.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        Task? active;
        int remaining;
        lock (gate)
        {
            stopped = true;
            remaining = adding + pending.Count;
            active = worker;
        }
        if (active is not null)
        {
            await shutdown.CancelAsync().ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await active.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        pending.Clear();
        shutdown.Dispose();
        if (remaining > 0 && logger is not null)
            ClaimsRemain(logger, remaining, wait.IsCanceled ? "canceled" : "timed out");
    }

    private async Task DrainAsync()
    {
        var delay = 50;
        var token = shutdown.Token;
        while (!token.IsCancellationRequested)
        {
            Pending item;
            lock (gate)
            {
                if (!pending.TryPeek(out item!))
                {
                    worker = null;
                    return;
                }
            }
            var left = item.Lifetime - Stopwatch.GetElapsedTime(item.Started);
            if (left <= TimeSpan.Zero || await TryReleaseAsync(item.Operation, left, token).ConfigureAwait(false))
            {
                lock (gate)
                {
                    pending.Dequeue();
                    SignalIfDrained();
                }
                delay = 50;
                continue;
            }
            var pause = TimeSpan.FromMilliseconds(delay);
            await Task.Delay(pause < left ? pause : left, token).ConfigureAwait(false);
            delay = Math.Min(delay * 2, 1000);
        }
    }

    private async Task<bool> TryReleaseAsync(CacheOperation release, TimeSpan left, CancellationToken token)
    {
        // A synchronous driver can outlive shutdown. Its task observes failures even after the worker stops waiting.
        var attempt = Task.Run(() => ReleaseAsync(release, left, token), token);
        return await attempt.WaitAsync(token).ConfigureAwait(false);
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Retry until the store answers or the claim expires.")]
    private async Task<bool> ReleaseAsync(CacheOperation release, TimeSpan left, CancellationToken token)
    {
        try
        {
            using var timeout = new CancellationTokenSource();
            // A driver can block its own cancellation callback. Keep that callback off the shutdown path.
            var cancellation = Task.CompletedTask;
            var registration = token.Register(() => cancellation = timeout.CancelAsync());
            try
            {
                timeout.CancelAfter(left < TimeSpan.FromSeconds(2) ? left : TimeSpan.FromSeconds(2));
                await driver.ExecuteAsync(release, timeout.Token).ConfigureAwait(false);
                return true;
            }
            finally
            {
                await registration.DisposeAsync().ConfigureAwait(false);
                await cancellation.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
        catch (Exception)
        {
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Claim cleanup {Reason}. {Count} uncertain idempotency claims retain their original lifetime.")]
    private static partial void ClaimsRemain(ILogger logger, int count, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The idempotency cleanup queue is full. An uncertain claim will expire at its original deadline.")]
    private static partial void QueueFull(ILogger logger);

    private sealed record Pending(CacheOperation Operation, long Started, TimeSpan Lifetime);
}
