using Larasharp.Framework.Foundation;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

[assembly: Larasharp.Framework.Foundation.PackageProvider<Larasharp.Framework.Cache.DatabaseCacheServiceProvider>]

namespace Larasharp.Framework.Cache;

/// <summary>Registers the database cache driver under the <c>database</c> store name.</summary>
public sealed class DatabaseCacheServiceProvider : IServiceProviderModule
{
    /// <summary>Identifies this package when registering SQL for a database driver.</summary>
    public const string Package = "Larasharp.Cache.Database";
    internal const string DriverKey = "database";

    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddDriverDependency<CacheOptions, DatabaseOptions>(DriverKey, static options => options.Store);
        // An application on another database may have this package and use another store, so it starts without the files.
        foreach (var files in PackageSql.FindAll(Package, typeof(DatabaseCacheServiceProvider).Assembly, "Larasharp.Framework.Cache.Sql"))
            services.AddSingleton(files with { IsRequired = false });
        services.AddAtomicStore(new AtomicStoreCandidate(5,
            provider => (provider.GetService<DatabaseOptions>() is not { } database || database.IsConfigured(provider))
                && provider.GetService<PackageSqlFiles>() is { } files && files.SupportsCentral(Package)
                ? files.CentralReach : null,
            provider =>
            {
                var app = provider.KeyIdentity() ?? throw new InvalidOperationException("No settings store is registered.");
                return new CacheAtomicStore(provider.GetRequiredKeyedService<ICacheDriver>(DriverKey),
                    provider.GetRequiredService<TimeProvider>(), $"{app.Name}:{app.Environment}");
            }));
        services.TryAddKeyedSingleton<ICacheDriver>(DriverKey, (provider, _) =>
            new DatabaseCache(provider.GetService<PackageSqlFiles>()
                ?? throw new InvalidOperationException("CACHE_STORE=database requires database services. Register them or use CACHE_STORE=array.")));
    }
}
