using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Database.Commands;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Database;

public sealed class DatabaseServiceProvider : IServiceProviderModule, ICommandProvider
{
    /// <summary>The commands of this package, which are also known without settings.</summary>
    public static IReadOnlyList<CommandEntry> CommandEntries { get; } =
    [
        typeof(MigrateCommand),
        typeof(MigrateStatusCommand),
        typeof(MigrateRollbackCommand),
        typeof(MigrateResetCommand),
        typeof(MigrateRefreshCommand),
        typeof(MigrateFreshCommand),
        typeof(DbWipeCommand),
        typeof(SeedCommand),
        typeof(MigrationsPublishCommand),
    ];

    /// <inheritdoc />
    public IReadOnlyList<CommandEntry> Commands => CommandEntries;

    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddTelemetrySource(DatabaseTelemetry.SourceName);
        services.AddSettings<DatabaseOptions>();
        services.TryAddSingleton(CreateManager);
        services.TryAddSingleton<IDatabaseManager>(static provider => provider.GetRequiredService<DatabaseManager>());
        services.TryAddSingleton<PackageSqlFiles>();
        services.TryAddScoped<IDatabaseConnection>(static provider =>
        {
            var connection = provider.GetRequiredService<IDatabaseManager>().CentralConnection();
            return DatabaseConnection.ScopeOf(connection);
        });
        services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database", timeout: TimeSpan.FromSeconds(5));
    }

    private static DatabaseManager CreateManager(IServiceProvider provider)
    {
        var options = provider.GetRequiredService<DatabaseOptions>();
        var driverName = options.ResolveDriverName(provider);
        provider.CheckDriver<IDatabaseDriver>("DB_CONNECTION", driverName ?? "");
        var driver = provider.GetRequiredKeyedService<IDatabaseDriver>(driverName!);
        var root = string.IsNullOrWhiteSpace(options.BasePath)
            ? provider.GetService<IHostEnvironment>()?.ContentRootPath
                ?? provider.GetService<SettingsStore>()?.BasePath
                ?? Directory.GetCurrentDirectory()
            : options.BasePath;
        return new DatabaseManager(provider, driver.ReadCentralSettings(provider, "default", root));
    }

    /// <summary>Finds missing SQL files before the first request or job needs them.</summary>
    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = services.GetService<DatabaseOptions>();
        if ((options is null || options.IsConfigured(services))
            && services.GetServices<PackageSql>().Any(static files => files.IsRequired))
        {
            services.GetRequiredService<PackageSqlFiles>().Check();
        }
        return Task.CompletedTask;
    }
}
