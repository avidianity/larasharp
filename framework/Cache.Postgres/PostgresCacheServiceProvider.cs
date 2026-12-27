using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Cache;

/// <summary>Registers the PostgreSQL cache driver under the <c>database</c> store name.</summary>
public sealed class PostgresCacheServiceProvider : IServiceProviderModule
{
    internal const string Package = "Larasharp.Cache.Postgres";

    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        // An application on another database may have this package and use another store, so it starts without the files.
        foreach (var files in PackageSql.FindAll(Package, typeof(PostgresCacheServiceProvider).Assembly, "Larasharp.Framework.Cache.Sql"))
            services.AddSingleton(files with { IsRequired = false });
        services.TryAddKeyedSingleton<ICacheDriver>("database", (provider, _) => HasFiles(provider)
            ? new PostgresCache(provider.GetRequiredService<PackageSqlFiles>())
            : throw new InvalidOperationException("CACHE_STORE=database requires PostgreSQL (DB_CONNECTION=pgsql). Use CACHE_STORE=array, redis, or null instead."));
    }

    private static bool HasFiles(IServiceProvider provider) =>
        provider.GetService<IDatabaseManager>()?.CentralOptions.Driver is { } driver
        && provider.GetServices<PackageSql>().Any(files => files.Package == Package && files.Driver == driver);
}
