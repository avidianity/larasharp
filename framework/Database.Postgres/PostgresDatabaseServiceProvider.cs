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
public sealed class PostgresDatabaseServiceProvider : IServiceProviderModule, IFailureDescriber
{
    /// <summary>
    /// Keeps a driver that the application registered under the same name before. Without a central PostgreSQL database there is no data source,
    /// so that the application can register its own.
    /// </summary>
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IFailureDescriber>(this));
        services.AddTelemetrySource("Npgsql");
        services.TryAddSingleton(new DefaultDatabaseDriver(PostgresConnectionOptions.DriverName));
        services.TryAddKeyedSingleton<IDatabaseDriver, PostgresDatabaseDriver>(PostgresConnectionOptions.DriverName);
        services.AddSettingsWhen<PostgresSettings>(IsSelected);

        // Code that asks for the data source expects the central database, so one that is already there must not win. After the first registration,
        // a package can replace it, and a second registration must not take that back.
        if (!IsCentral(services) || services.Any(static service => service.ServiceType == typeof(CentralDataSource)))
            return;
        services.AddSingleton<CentralDataSource>();
        services.Replace(ServiceDescriptor.Singleton(OpenCentral));
    }

    private static NpgsqlDataSource OpenCentral(IServiceProvider provider) =>
        provider.GetRequiredService<IDatabaseManager>().CentralConnection().WriteSource as NpgsqlDataSource
        ?? throw new InvalidOperationException(
            "The central database is not PostgreSQL, because the default driver changed after the PostgreSQL package registered. Select the driver with DB_CONNECTION.");

    /// <summary>The settings are final before the first provider registers. Only a default driver can still change, and an application selects its driver instead.</summary>
    private static bool IsCentral(IServiceCollection services)
    {
        if (!services.IncludesSettings<PostgresSettings>())
            return false;
        var fallback = services.LastOrDefault(static service => service.ServiceType == typeof(DefaultDatabaseDriver))?.ImplementationInstance as DefaultDatabaseDriver;
        return (services.Settings<DatabaseOptions>().Driver ?? fallback?.Name) == PostgresConnectionOptions.DriverName && IsConfigured(services);
    }

    /// <summary>A wrong value stops the startup in the check of the settings. Commands that need no database still work.</summary>
    private static bool IsConfigured(IServiceCollection services)
    {
        try
        {
            return services.Settings<PostgresSettings>().IsConfigured;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static bool IsSelected(IServiceProvider provider) =>
        provider.FindSettings<DatabaseOptions>()?.ResolveDriverName(provider) == PostgresConnectionOptions.DriverName;

    /// <summary>Marks that the data source of the central database was registered.</summary>
    private sealed class CentralDataSource;

    string? IFailureDescriber.Describe(Exception error) =>
        error is NpgsqlException and not PostgresException ? PostgresErrors.DescribeConnectionFailure(error) : null;
}
