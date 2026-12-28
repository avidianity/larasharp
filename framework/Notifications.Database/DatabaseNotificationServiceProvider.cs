using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Notifications.Drivers;
using Microsoft.Extensions.DependencyInjection.Extensions;

[assembly: PackageProvider<Larasharp.Framework.Notifications.DatabaseNotificationServiceProvider>]

namespace Larasharp.Framework.Notifications;

/// <summary>Registers <see cref="DatabaseNotificationStore"/>, its embedded SQL dialects, and its startup table check.</summary>
/// <param name="configure">Changes the settings in code, after they are read from the environment.</param>
public sealed class DatabaseNotificationServiceProvider(Action<DatabaseNotificationSettings>? configure) : IServiceProviderModule
{
    internal const string Package = "Larasharp.Notifications.Database";

    internal static IReadOnlyList<PackageSql> Files { get; } =
        PackageSql.FindAll(Package, typeof(DatabaseNotificationServiceProvider).Assembly, "Larasharp.Framework.Notifications.Sql");

    /// <summary>Uses the settings from the environment.</summary>
    public DatabaseNotificationServiceProvider()
        : this(configure: null)
    {
    }

    /// <inheritdoc />
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        RegisterSettings(services);

        services.AddSettingsRequirement<DatabaseOptions>(static provider =>
            provider.GetService<INotificationStore>() is DatabaseNotificationStore);

        foreach (var files in Files)
        {
            services.AddSingleton(provider =>
            {
                var settings = provider.GetService<DatabaseNotificationSettings>() ?? new DatabaseNotificationSettings();
                var raw = settings.MigrationFolder;
                var isCentral = settings.IsCentralTable;
                var migrate = isCentral ? "migrate" : "tenant:migrate";
                return files with
                {
                    MigrationFolder = raw,
                    NextStep = $"Next, run '{migrate}'.",
                    IsRequired = false,
                    MissingTableMessage = $"The table notifications is missing. Run 'larasharp migrations:publish' and 'larasharp {migrate}'.",
                };
            });
        }

        services.TryAddSingleton<INotificationStore>(static provider =>
            new DatabaseNotificationStore(
                provider.GetService<PackageSqlFiles>()
                    ?? throw new InvalidOperationException("Larasharp.Notifications.Database requires database services. Configure a database or register another INotificationStore."),
                provider.GetRequiredService<IDatabaseManager>(),
                provider.GetService<DatabaseNotificationSettings>()));

        services.AddHealthChecks().AddCheck<DatabaseNotificationHealthCheck>("notifications", timeout: TimeSpan.FromSeconds(5));
    }

    /// <inheritdoc />
    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        cancellationToken.ThrowIfCancellationRequested();
        var database = services.GetService<DatabaseOptions>();
        if (database is not null && !database.IsConfigured(services))
            return Task.CompletedTask;
        if (services.GetService<INotificationStore>() is not DatabaseNotificationStore)
            return Task.CompletedTask;
        services.GetRequiredService<PackageSqlFiles>().Check(Package);
        return Task.CompletedTask;
    }

    private void RegisterSettings(IServiceCollection services)
    {
        var appliedInStore = false;
        if (configure is not null && FindStore(services) is { } store)
        {
            try
            {
                store.Change<DatabaseNotificationSettings>((current, _) =>
                {
                    var copy = current with { };
                    configure(copy);
                    return copy;
                });
                appliedInStore = true;
            }
            catch (InvalidOperationException)
            {
                // Store was already frozen by ConfigurationServiceProvider; wrap the factory registered by AddSettings below.
            }
        }

        services.AddSettings<DatabaseNotificationSettings>();
        if (configure is null || appliedInStore)
            return;

        if (services.LastOrDefault(static d => d.ServiceType == typeof(DatabaseNotificationSettings) && !d.IsKeyedService) is { ImplementationFactory: { } inner })
        {
            services.Replace(ServiceDescriptor.Singleton<DatabaseNotificationSettings>(provider =>
            {
                var copy = (DatabaseNotificationSettings)inner(provider) with { };
                configure(copy);
                return copy;
            }));
            return;
        }

        var fallback = new DatabaseNotificationSettings();
        configure(fallback);
        services.Replace(ServiceDescriptor.Singleton(fallback));
    }

    private static SettingsStore? FindStore(IServiceCollection services)
    {
        var store = services.LastOrDefault(static d => d.ServiceType == typeof(SettingsStore) && !d.IsKeyedService)?.ImplementationInstance as SettingsStore;
        var options = services.LastOrDefault(static d => d.ServiceType == typeof(ApplicationOptions) && !d.IsKeyedService)?.ImplementationInstance as ApplicationOptions;
        return store ?? options?.Settings;
    }
}
