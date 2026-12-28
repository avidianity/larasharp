using Larasharp.Framework.Foundation.Isolation;
using System.Text.Json;

namespace Larasharp.Framework.Cache;

/// <summary>Serves a cached value while it is stale, and replaces it once in the background.</summary>
internal sealed class FlexibleValue<T>(
    CacheStore store,
    CacheStoreServices? services,
    string key,
    TimeSpan freshTtl,
    TimeSpan staleTtl,
    JsonSerializerOptions? options)
{
    private static readonly TimeSpan MaxLockTtl = TimeSpan.FromSeconds(30);

    /// <summary>Uses a factory without services. A value that is missing is computed in the scope of the caller.</summary>
    internal Task<T> GetAsync(Func<Task<T>> factory, Action<Task>? onRefresh) =>
        GetAsync(() => ComputeAsync(factory), () => StartRefresh(factory), onRefresh);

    /// <summary>Uses a factory that receives the services of a new scope on every run.</summary>
    internal Task<T> GetAsync(Func<IServiceProvider, Task<T>> factory, Action<Task>? onRefresh)
    {
        var work = services?.Work ?? throw new InvalidOperationException("A factory that needs services requires a store from CacheManager.");
        return GetAsync(
            () => work.RunAsync(scoped => ComputeAsync(() => factory(scoped))),
            () => work.StartAsync(scoped => RefreshAsync(() => factory(scoped)), LogFailureAsync),
            onRefresh);
    }

    private async Task<T> GetAsync(Func<Task<T>> compute, Func<Task> startRefresh, Action<Task>? onRefresh)
    {
        if (await ReadAsync().ConfigureAwait(false) is not { } entry)
            return await compute().ConfigureAwait(false);
        if (store.Now >= entry.FreshUntil)
        {
            var refresh = startRefresh();
            onRefresh?.Invoke(refresh);
        }

        return entry.Value;
    }

    private Task StartRefresh(Func<Task<T>> factory) => services is null
        ? DetachedFlow.Run(async () =>
        {
            try
            {
                await RefreshAsync(factory).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // A store without services has no log. It keeps serving the stale value.
            }
        })
        : services.Work.StartAsync(_ => RefreshAsync(factory), LogFailureAsync);

    private async Task RefreshAsync(Func<Task<T>> factory)
    {
        var lockKey = $"flexible:{key}";
        if (await store.AcquireAsync(lockKey, staleTtl < MaxLockTtl ? staleTtl : MaxLockTtl).ConfigureAwait(false) is not { } owner)
            return;
        try
        {
            if (await ReadAsync().ConfigureAwait(false) is not { } latest || store.Now >= latest.FreshUntil)
                await ComputeAsync(factory).ConfigureAwait(false);
        }
        finally
        {
            await store.ReleaseAsync(lockKey, owner).ConfigureAwait(false);
        }
    }

    private async Task<T> ComputeAsync(Func<Task<T>> factory)
    {
        var value = await factory().ConfigureAwait(false);
        await store.PutAsync(key, new Entry(store.Now + (long)freshTtl.TotalMilliseconds, value), staleTtl, options).ConfigureAwait(false);
        return value;
    }

    private Task<Entry?> ReadAsync() => store.GetAsync<Entry>(key, options);

    private async Task LogFailureAsync(Exception error)
    {
        FlexibleLog.RefreshFailed(services!.Logger, key);
        if (services.Exceptions is { } handler)
            await handler.ReportAsync(error, CancellationToken.None).ConfigureAwait(false);
    }

    private sealed record Entry(long FreshUntil, T Value);
}
