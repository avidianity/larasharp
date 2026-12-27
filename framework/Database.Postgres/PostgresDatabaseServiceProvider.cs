using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

[assembly: PackageProvider<Larasharp.Framework.Database.PostgresDatabaseServiceProvider>]

namespace Larasharp.Framework.Database;

/// <summary>Registers the PostgreSQL driver under the <c>pgsql</c> connection name, and the data source of the central connection.</summary>
public sealed class PostgresDatabaseServiceProvider : IServiceProviderModule
{
    /// <summary>Keeps a driver that the application registered under the same name before.</summary>
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddKeyedSingleton<IDatabaseDriver, PostgresDatabaseDriver>(PostgresConnectionOptions.DriverName);
        services.TryAddSingleton(CentralDataSource);
    }

    /// <summary>Gives no data source when the application uses another database, so that a package can ask whether there is one.</summary>
    private static NpgsqlDataSource CentralDataSource(IServiceProvider services) =>
        (services.GetService<IDatabaseManager>()?.CentralConnection().WriteSource as NpgsqlDataSource)!;
}
