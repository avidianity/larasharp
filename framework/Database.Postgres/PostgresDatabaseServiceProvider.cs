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
        services.AddSettingsWhen<PostgresSettings>(IsSelected);

        if (!ShouldOfferDataSource(services) || services.Any(static service => service.ServiceType == typeof(CentralDataSource)))
            return;
        var previous = services.LastOrDefault(static service => service.ServiceType == typeof(NpgsqlDataSource) && !service.IsKeyedService);
        services.AddSingleton<CentralDataSource>();
        services.Replace(ServiceDescriptor.Singleton<NpgsqlDataSource>(provider =>
        {
            if (IsSelected(provider) && provider.FindSettings<PostgresSettings>()?.IsConfigured == true)
                return (NpgsqlDataSource)provider.GetRequiredService<IDatabaseManager>().CentralConnection().WriteSource;
            return ResolvePrevious(previous, provider);
        }));
    }

    private static bool ShouldOfferDataSource(IServiceCollection services)
    {
        if (!services.HasSettings())
            return false;
        var configured = services.Settings<DatabaseOptions>().Driver;
        var currentDefault = services.LastOrDefault(static service => service.ServiceType == typeof(DefaultDatabaseDriver))
            ?.ImplementationInstance is DefaultDatabaseDriver driver ? driver.Name : null;
        if ((configured ?? currentDefault) != PostgresConnectionOptions.DriverName)
            return false;
        var store = services.LastOrDefault(static s => s.ServiceType == typeof(SettingsStore) && !s.IsKeyedService)?.ImplementationInstance as SettingsStore
            ?? (services.LastOrDefault(static s => s.ServiceType == typeof(ApplicationOptions) && !s.IsKeyedService)?.ImplementationInstance as ApplicationOptions)?.Settings;
        if (store is null)
            return false;
        return store.TryGet<PostgresSettings>(out var settings)
            ? settings.IsConfigured
            : PostgresSettings.IsConfiguredPassword(store.CreateEnv().OptionalSecret("DB_PASSWORD")?.Reveal());
    }

    private static bool IsSelected(IServiceProvider provider) =>
        provider.FindSettings<DatabaseOptions>()?.ResolveDriverName(provider) == PostgresConnectionOptions.DriverName;

    private static NpgsqlDataSource ResolvePrevious(ServiceDescriptor? previous, IServiceProvider provider) =>
        previous switch
        {
            { ImplementationInstance: NpgsqlDataSource instance } => instance,
            { ImplementationFactory: { } factory } => (NpgsqlDataSource)factory(provider),
            _ => null!,
        };

    /// <summary>Marks that the data source of the central database was registered.</summary>
    private sealed class CentralDataSource;
}
