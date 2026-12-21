using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Larasharp.Framework.Cache;

/// <summary>Registers the PostgreSQL cache driver under the <c>database</c> store name.</summary>
public sealed class PostgresCacheServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddKeyedSingleton<ICacheDriver>("database", (provider, _) =>
            new PostgresCache(provider.GetRequiredService<NpgsqlDataSource>()));
    }
}
