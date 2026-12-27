namespace Larasharp.Framework.Http;

/// <summary>Drain the stores together before the container disposes the connections they use.</summary>
internal sealed class HttpCacheShutdown : IHostedService
{
    private readonly List<IAsyncDisposable> stores = [];

    internal T Track<T>(T store) where T : IAsyncDisposable
    {
        lock (stores)
            stores.Add(store);
        return store;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken)
    {
        IAsyncDisposable[] snapshot;
        lock (stores)
            snapshot = [.. stores];
        return Task.WhenAll(snapshot.Select(store => store.DisposeAsync().AsTask()));
    }
}
