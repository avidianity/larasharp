using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Http.Idempotency;
using Larasharp.Framework.Http.RateLimiting;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Http.Contracts;
using Microsoft.Extensions.Options;
using Larasharp.Framework.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Http;

/// <summary>Registers rate limits and idempotency claims backed by the application cache.</summary>
public static class HttpCacheServices
{
    /// <summary>Uses the selected cache driver and stops pending writes with the host.</summary>
    public static void AddHttpCacheStores(this IServiceCollection services, SettingsStore options)
    {
        ArgumentNullException.ThrowIfNull(options);
        services.TryAddSingleton<HttpCacheShutdown>();
        services.AddHostedService(provider => provider.GetRequiredService<HttpCacheShutdown>());
        var prefix = HttpCacheKeys.Prefix(options.Get<AppOptions>());
        ICacheDriver Driver(IServiceProvider provider) => provider.GetRequiredKeyedService<ICacheDriver>(options.Get<CacheOptions>().Store);
        services.TryAddSingleton<IThrottleStore>(provider =>
        {
            var driver = Driver(provider);
            var time = provider.GetRequiredService<TimeProvider>();
            return driver is ArrayCache or NullCache
                ? new MemoryThrottleStore(time)
                : provider.GetRequiredService<HttpCacheShutdown>().Track(new CacheThrottleStore(driver, prefix, time));
        });
        services.TryAddSingleton<IIdempotencyClaimStore>(provider =>
        {
            var driver = Driver(provider);
            var http = provider.GetRequiredService<IOptions<HttpOptions>>().Value;
            return driver is ArrayCache or NullCache
                ? new MemoryIdempotencyClaimStore(provider.GetRequiredService<TimeProvider>(), http.IdempotencyLifetime,
                    http.MaxIdempotencyEntries, http.MaxIdempotencyBodyBytes)
                : provider.GetRequiredService<HttpCacheShutdown>().Track(new CacheIdempotencyClaimStore(
                    driver, prefix, http.IdempotencyLifetime, provider.GetService<ILogger<CacheIdempotencyClaimStore>>()));
        });
    }
}
