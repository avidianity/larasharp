using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StackExchange.Redis;

namespace Larasharp.Framework.Cache;

/// <summary>Registers the Redis cache driver under the <c>redis</c> store name.</summary>
public sealed class RedisCacheServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddKeyedSingleton<ICacheDriver>("redis", (provider, _) =>
            new RedisCache(provider.GetRequiredService<ConnectionMultiplexer>().GetDatabase()));
    }
}
