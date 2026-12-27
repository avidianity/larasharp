using Larasharp.Framework.Http.Contracts;

namespace Larasharp.Framework.Http;

/// <summary>Keep the stores available until the web server finishes every request, including during concurrent shutdown.</summary>
internal sealed class HttpCacheShutdown : IHostedLifecycleService
{
    private readonly List<IHttpCacheStore> stores = [];
    private bool stopped;

    internal T Track<T>(T store) where T : IHttpCacheStore
    {
        lock (stores)
        {
            if (!stopped)
            {
                stores.Add(store);
                return store;
            }
        }
        // A newly constructed store has no work to drain. Close it before the caller can use it.
        _ = store.StopAsync(new CancellationToken(true));
        return store;
    }

    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken)
    {
        IHttpCacheStore[] snapshot;
        lock (stores)
        {
            stopped = true;
            snapshot = [.. stores];
        }
        return Task.WhenAll(snapshot.Select(store => store.StopAsync(cancellationToken)));
    }
}
