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
        services.AddSettings<DatabaseNotificationSettings>();
        if (configure is not null)
        {
            services.Replace(ServiceDescriptor.Singleton<DatabaseNotificationSettings>(provider =>
            {
                var settings = provider.GetService<SettingsStore>()?.Get<DatabaseNotificationSettings>() ?? new DatabaseNotificationSettings();
                var copy = settings with { };
                configure(copy);
                return copy;
            }));
        }

        services.AddSettingsRequirement<DatabaseOptions>(static provider =>
            provider.GetService<INotificationStore>() is DatabaseNotificationStore);

        foreach (var files in Files)
        {
            services.AddSingleton(provider =>
            {
                var settings = provider.GetService<DatabaseNotificationSettings>() ?? new DatabaseNotificationSettings();
                var folder = settings.NormalizedMigrationFolder;
                var isCentral = settings.IsCentralTable;
                var migrate = isCentral ? "migrate" : "tenant:migrate";
                return files with
                {
                    MigrationFolder = folder.Length > 0 ? folder : DatabaseNotificationSettings.CentralFolder,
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
                provider.GetRequiredService<IDatabaseManager>()));

        services.AddHealthChecks().AddCheck<DatabaseNotificationHealthCheck>("notifications", timeout: TimeSpan.FromSeconds(5));
    }
}
