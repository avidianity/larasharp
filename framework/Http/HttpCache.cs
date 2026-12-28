using Larasharp.Framework.Foundation.Isolation;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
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
            if (operation.Verb == CacheVerb.Add)
                releases.BeginAdd();
            // Never carry the request scope into the driver. A driver that blocks would hold the pool threads that the time limit needs.
            Task Work() => RunAsync(operation, result, accepted, token);
            _ = driver.BlocksThreads ? DetachedFlow.RunOnOwnThread(Work) : DetachedFlow.Run(Work);
        }
        return result.Task;
    }

    internal Task StopAsync(CancellationToken cancellationToken)
    {
        lock (gate)
        {
            stopped = true;
            return releases.StopAsync(cancellationToken);
        }
    }

    internal ValueTask DisposeAsync()
    {
        lock (gate)
        {
            stopped = true;
            return releases.DisposeAsync();
        }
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
        if (operation.Verb == CacheVerb.Add)
        {
            var uncertain = !await accepted.ConfigureAwait(false) && (outcome.Error is not null || outcome.Entry is not null);
            releases.FinishAdd(uncertain ? operation : null, started);
        }
    }

    private sealed record Outcome(CacheEntry? Entry, Exception? Error);
}
