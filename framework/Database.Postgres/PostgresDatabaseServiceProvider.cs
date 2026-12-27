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
    /// <summary>
    /// Keeps a driver that the application registered under the same name before. Without a central PostgreSQL database there is no data source,
    /// so that the application can register its own.
    /// </summary>
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddTelemetrySource("Npgsql");
        services.TryAddSingleton(new DefaultDatabaseDriver(PostgresConnectionOptions.DriverName));
        services.TryAddKeyedSingleton<IDatabaseDriver, PostgresDatabaseDriver>(PostgresConnectionOptions.DriverName);

        if (!services.IncludesSettings<PostgresSettings>())
            return;
        var selected = services.Settings<DatabaseOptions>().Driver;
        var isSelected = string.IsNullOrWhiteSpace(selected) || selected == PostgresConnectionOptions.DriverName;
        if (!isSelected)
            return;

        services.AddSettings<PostgresSettings>();

        // Code that asks for the data source expects the central database, so one that is already there must not win. After the first registration,
        // a package can replace it, and a second registration must not take that back.
        if (!services.Settings<PostgresSettings>().IsConfigured
            || services.Any(static service => service.ServiceType == typeof(CentralDataSource)))
            return;
        services.AddSingleton<CentralDataSource>();
        services.Replace(ServiceDescriptor.Singleton(
            static provider => (NpgsqlDataSource)provider.GetRequiredService<IDatabaseManager>().CentralConnection().WriteSource));
    }

    /// <summary>Marks that the data source of the central database was registered.</summary>
    private sealed class CentralDataSource;
}
