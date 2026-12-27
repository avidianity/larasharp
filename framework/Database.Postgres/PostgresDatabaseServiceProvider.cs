using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

[assembly: PackageProvider<Larasharp.Framework.Database.PostgresDatabaseServiceProvider>]

namespace Larasharp.Framework.Database;

/// <summary>Registers the PostgreSQL driver under the <c>pgsql</c> connection name, and the data source of a central PostgreSQL database.</summary>
public sealed class PostgresDatabaseServiceProvider : IServiceProviderModule
{
    private static readonly ServiceDescriptor CentralDataSource = ServiceDescriptor.Singleton(
        static provider => (NpgsqlDataSource)provider.GetRequiredService<IDatabaseManager>().CentralConnection().WriteSource);

    /// <summary>
    /// Keeps a driver that the application registered under the same name before. Without a central PostgreSQL database there is no data source,
    /// so that the application can register its own.
    /// </summary>
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddKeyedSingleton<IDatabaseDriver, PostgresDatabaseDriver>(PostgresConnectionOptions.DriverName);
        // The queue, the cache and the locks take this data source, so one that is already there must not win. A second registration changes nothing.
        if (IsCentral(services) && !services.Contains(CentralDataSource))
            services.Replace(CentralDataSource);
    }

    private static bool IsCentral(IServiceCollection services) =>
        services.LastOrDefault(static service => service.ServiceType == typeof(ApplicationOptions))?.ImplementationInstance
            is ApplicationOptions { DatabaseConfigured: true, Database.Driver: PostgresConnectionOptions.DriverName };
}
