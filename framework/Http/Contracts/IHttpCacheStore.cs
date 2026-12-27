namespace Larasharp.Framework.Http.Contracts;

internal interface IHttpCacheStore : IAsyncDisposable
{
    Task StopAsync(CancellationToken cancellationToken);
}
