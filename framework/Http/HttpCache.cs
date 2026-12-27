using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Http.Exceptions;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Http;

internal sealed class HttpCache(ICacheDriver driver)
{
    private const int Capacity = 64;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);
    private readonly Lock gate = new();
    private readonly HashSet<Task> running = [];
    private bool stopped;
    private volatile bool disposed;

    internal async Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = new TaskCompletionSource<Outcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        var accepted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(Limit);
        var token = deadline.Token;
        lock (gate)
        {
            running.RemoveWhere(static task => task.IsCompleted);
            if (stopped || running.Count >= Capacity)
                throw HttpException.CacheUnavailable();

            // SQLite can block before returning a task. Keep both the call and any cleanup outside the request scope.
            running.Add(DetachedFlow.Run(() => RunAsync(operation, result, accepted.Task, token)));
        }

        try
        {
            var outcome = await result.Task.WaitAsync(Limit, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (outcome.Error is not null)
                throw HttpException.CacheUnavailable(outcome.Error);
            accepted.SetResult(true);
            return outcome.Entry;
        }
        catch (TimeoutException error)
        {
            throw HttpException.CacheUnavailable(error);
        }
        finally
        {
            accepted.TrySetResult(false);
        }
    }

    internal async ValueTask StopAsync()
    {
        Task[] pending;
        lock (gate)
        {
            stopped = true;
            pending = [.. running];
        }
        await Task.WhenAll(pending).WaitAsync(Limit).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        disposed = true;
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Observe driver errors even when the HTTP request has left.")]
    private async Task RunAsync(CacheOperation operation, TaskCompletionSource<Outcome> result, Task<bool> accepted, CancellationToken token)
    {
        var started = Stopwatch.GetTimestamp();
        Outcome outcome;
        try
        {
            token.ThrowIfCancellationRequested();
            outcome = new(await driver.ExecuteAsync(operation, token).ConfigureAwait(false), null);
        }
        catch (Exception error)
        {
            outcome = new(null, error);
        }
        result.SetResult(outcome);

        // Wait for Add to finish before sending a release on the same driver, including after a Redis client timeout.
        if (operation.Verb == CacheVerb.Add && !await accepted.ConfigureAwait(false)
            && (outcome.Error is not null || outcome.Entry is not null))
            await ReleaseAsync(operation, started).ConfigureAwait(false);
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Retry an uncertain write until the store answers or the claim expires.")]
    private async Task ReleaseAsync(CacheOperation add, long started)
    {
        var release = new CacheOperation(add.Scope, add.Key, CacheVerb.Release, Expected: add.Value);
        var delay = 50;
        while (!disposed)
        {
            var left = add.Lifetime!.Value - Stopwatch.GetElapsedTime(started);
            if (left <= TimeSpan.Zero)
                return;
            using var timeout = new CancellationTokenSource(left < Limit ? left : Limit);
            try
            {
                await driver.ExecuteAsync(release, timeout.Token).ConfigureAwait(false);
                return;
            }
            catch (Exception)
            {
                var pause = TimeSpan.FromMilliseconds(delay);
                await Task.Delay(pause < left ? pause : left).ConfigureAwait(false);
                delay = Math.Min(delay * 2, 5000);
            }
        }
    }

    private sealed record Outcome(CacheEntry? Entry, Exception? Error);
}
