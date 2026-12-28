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
public sealed class DatabaseNotificationServiceProvider : IServiceProviderModule
{
    /// <summary>The package name under which embedded notification SQL dialects are registered.</summary>
    public const string Package = "Larasharp.Notifications.Database";

    internal static IReadOnlyList<PackageSql> Files { get; } =
        PackageSql.FindAll(Package, typeof(DatabaseNotificationServiceProvider).Assembly, "Larasharp.Framework.Notifications.Sql");

    /// <inheritdoc />
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSettings<DatabaseNotificationSettings>();

        services.AddSettingsRequirement<DatabaseOptions>(static provider =>
            provider.GetService<INotificationStore>() is DatabaseNotificationStore);

        foreach (var files in Files)
        {
            services.AddSingleton(provider =>
            {
                var settings = provider.GetService<DatabaseNotificationSettings>() ?? new DatabaseNotificationSettings();
                var migrate = settings.IsCentralTable ? "migrate" : "tenant:migrate";
                return files with
                {
                    MigrationFolder = settings.MigrationFolder,
                    NextStep = $"Next, run '{migrate}'.",
                    IsRequired = false,
                    MissingTableMessage = $"The table notifications is missing. Run 'dotnet run --project app -- migrations:publish' and 'dotnet run --project app -- {migrate}'.",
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
}
