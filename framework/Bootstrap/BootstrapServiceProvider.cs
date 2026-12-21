using Larasharp.Framework.Bootstrap.Http;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Queue;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Larasharp.Framework.Bootstrap;

public sealed class BootstrapServiceProvider(ApplicationOptions options) : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        new PostgresCacheServiceProvider().Register(services);
        new RedisCacheServiceProvider().Register(services);
        new AzureFilesystemServiceProvider().Register(services);
        new PostgresQueueServiceProvider().Register(services);
        new RedisQueueServiceProvider().Register(services);

        if (options.RedisConnection is null || options.Cache.Store != "redis")
            return;
        services.AddSingleton(provider => HttpRedis.Create(options, provider.GetRequiredService<ConnectionMultiplexer>()));
        services.AddSingleton<IThrottleStore>(provider =>
            new RedisThrottleStore(provider.GetRequiredService<HttpRedis>(), provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IIdempotencyClaimStore>(provider =>
            new RedisIdempotencyClaimStore(
                provider.GetRequiredService<HttpRedis>(),
                provider.GetRequiredService<IOptions<HttpOptions>>().Value.IdempotencyLifetime));
    }
}
