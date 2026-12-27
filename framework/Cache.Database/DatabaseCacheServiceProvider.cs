using Larasharp.Framework.Foundation;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Database;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Cache;

/// <summary>Registers the database cache driver under the <c>database</c> store name.</summary>
public sealed class DatabaseCacheServiceProvider : IServiceProviderModule
{
    internal const string Package = "Larasharp.Cache.Database";

    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        // An application on another database may have this package and use another store, so it starts without the files.
        foreach (var files in PackageSql.FindAll(Package, typeof(DatabaseCacheServiceProvider).Assembly, "Larasharp.Framework.Cache.Sql"))
            services.AddSingleton(files with { IsRequired = false });
        services.AddAtomicStore(new AtomicStoreCandidate(5,
            provider => provider.GetService<ApplicationOptions>() is { DatabaseConfigured: true }
                && provider.GetService<PackageSqlFiles>() is { } files && files.SupportsCentral(Package)
                ? files.CentralReach : null,
            provider =>
            {
                var app = provider.GetRequiredService<ApplicationOptions>().App;
                return new CacheAtomicStore(provider.GetRequiredKeyedService<ICacheDriver>("database"),
                    provider.GetRequiredService<TimeProvider>(), $"{app.Name}:{app.Environment}");
            }));
        services.TryAddKeyedSingleton<ICacheDriver>("database", (provider, _) =>
            new DatabaseCache(provider.GetService<PackageSqlFiles>()
                ?? throw new InvalidOperationException("CACHE_STORE=database requires database services. Register them or use CACHE_STORE=array.")));
    }
}
