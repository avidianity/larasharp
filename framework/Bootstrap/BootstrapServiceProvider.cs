using Larasharp.Framework.Bootstrap.Http;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Contracts;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Larasharp.Framework.Bootstrap;

public sealed class BootstrapServiceProvider(ApplicationOptions options) : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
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
