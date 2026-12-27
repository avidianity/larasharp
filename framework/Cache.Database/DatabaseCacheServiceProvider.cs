using Larasharp.Framework.Foundation;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Cache;

/// <summary>Registers the database cache driver under the <c>database</c> store name.</summary>
public sealed class DatabaseCacheServiceProvider : IServiceProviderModule
{
    internal const string Package = "Larasharp.Cache.Database";
    internal const string DriverKey = "database";

    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddKeyedSingleton(DriverKey, this);
        services.AddSingleton(new DatabaseRequirement(static provider =>
            provider.GetKeyedService<DatabaseCacheServiceProvider>(provider.GetService<ApplicationOptions>()?.Cache.Store ?? "") is not null));
        // An application on another database may have this package and use another store, so it starts without the files.
        foreach (var files in PackageSql.FindAll(Package, typeof(DatabaseCacheServiceProvider).Assembly, "Larasharp.Framework.Cache.Sql"))
            services.AddSingleton(files with { IsRequired = false });
        services.AddAtomicStore(new AtomicStoreCandidate(5,
            provider => (provider.GetService<DatabaseOptions>() is not { } database || database.IsConfigured(provider))
                && provider.GetService<PackageSqlFiles>() is { } files && files.SupportsCentral(Package)
                ? files.CentralReach : null,
            provider =>
            {
                var app = provider.GetRequiredService<ApplicationOptions>().App;
                return new CacheAtomicStore(provider.GetRequiredKeyedService<ICacheDriver>(DriverKey),
                    provider.GetRequiredService<TimeProvider>(), $"{app.Name}:{app.Environment}");
            }));
        services.TryAddKeyedSingleton<ICacheDriver>(DriverKey, (provider, _) =>
            new DatabaseCache(provider.GetService<PackageSqlFiles>()
                ?? throw new InvalidOperationException("CACHE_STORE=database requires database services. Register them or use CACHE_STORE=array.")));
    }
}
