using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;

namespace Larasharp.Framework.Http;

internal sealed class HttpCache(ICacheDriver driver)
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);

    internal async Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Limit);
        try
        {
            return await driver.ExecuteAsync(operation, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException error) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("The HTTP cache did not respond within two seconds.", error);
        }
    }
}
