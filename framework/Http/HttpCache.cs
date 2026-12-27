using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Http.Exceptions;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Http;

[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable",
    Justification = "A detached driver can release the semaphore after shutdown. No wait handle is allocated.")]
internal sealed class HttpCache(ICacheDriver driver, ILogger? logger = null)
{
    private const int Capacity = 64;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);
    private readonly SemaphoreSlim places = new(Capacity, Capacity);
    private readonly Lock gate = new();
    private readonly HashSet<Task> running = [];
    private readonly ClaimReleases releases = new(driver, logger);
    private bool stopped;

    internal async Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(Limit);
        var token = deadline.Token;
        var accepted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await places.WaitAsync(token).ConfigureAwait(false);
            var result = Start(operation, accepted.Task, token);
            var outcome = await result.WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (outcome.Error is not null)
                throw HttpException.CacheUnavailable(outcome.Error);
            accepted.SetResult(true);
            return outcome.Entry;
        }
        catch (OperationCanceledException error) when (!cancellationToken.IsCancellationRequested)
        {
            throw HttpException.CacheUnavailable(error);
        }
        finally
        {
            accepted.TrySetResult(false);
        }
    }

    private Task<Outcome> Start(CacheOperation operation, Task<bool> accepted, CancellationToken token)
    {
        var result = new TaskCompletionSource<Outcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            if (stopped)
            {
                places.Release();
                throw HttpException.CacheUnavailable();
            }
            running.RemoveWhere(static task => task.IsCompleted);
            // SQLite can block before returning a task. Never carry the request scope into the driver.
            running.Add(DetachedFlow.Run(() => RunAsync(operation, result, accepted, token)));
        }
        return result.Task;
    }

    internal async ValueTask StopAsync()
    {
        Task[] pending;
        lock (gate)
        {
            stopped = true;
            pending = [.. running];
        }
        await Task.WhenAll(pending).WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await releases.DisposeAsync().ConfigureAwait(false);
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
        finally
        {
            places.Release();
        }
        result.SetResult(outcome);

        // An owner is safe to release only after Add has returned and the request has declined the result.
        if (operation.Verb == CacheVerb.Add && !await accepted.ConfigureAwait(false)
            && (outcome.Error is not null || outcome.Entry is not null))
            releases.Enqueue(operation, started);
    }

    private sealed record Outcome(CacheEntry? Entry, Exception? Error);
}
