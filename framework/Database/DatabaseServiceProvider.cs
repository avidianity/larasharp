using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Database.Commands;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Database;

public sealed class DatabaseServiceProvider(ApplicationOptions options) : IServiceProviderModule, ICommandProvider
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
        // The package of a driver asks for the selected driver when it registers itself.
        services.TryAddSingleton(options);
        if (!options.DatabaseConfigured)
        {
            // The driver refuses these settings, so a package that needs its SQL files names the setting to change.
            services.AddSingleton(provider => new PackageSqlFiles(CreateManager(provider), provider.GetServices<PackageSql>()));
            return;
        }

        services.AddSingleton(CreateManager);
        services.AddSingleton<IDatabaseManager>(provider => provider.GetRequiredService<DatabaseManager>());
        services.AddSingleton<PackageSqlFiles>();
        services.AddScoped<IDatabaseConnection>(provider =>
        {
            var connection = provider.GetRequiredService<IDatabaseManager>().CentralConnection();
            return DatabaseConnection.ScopeOf(connection);
        });
        if (options.App.Environment == "production" || options.Cache.Store == "database" || options.Queue.Connection == "database")
            services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database", timeout: TimeSpan.FromSeconds(5));
    }

    private DatabaseManager CreateManager(IServiceProvider provider)
    {
        provider.CheckDriver<IDatabaseDriver>("DB_CONNECTION", options.Database.Driver);
        var driver = provider.GetRequiredKeyedService<IDatabaseDriver>(options.Database.Driver);
        var root = provider.GetService<IHostEnvironment>()?.ContentRootPath ?? Directory.GetCurrentDirectory();
        return new DatabaseManager(provider, DatabaseSettings.Read(options, driver, "default", root));
    }

    /// <summary>Finds missing SQL files before the first request or job needs them.</summary>
    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (options.DatabaseConfigured && services.GetServices<PackageSql>().Any(static files => files.IsRequired))
            services.GetRequiredService<PackageSqlFiles>().Check();
        return Task.CompletedTask;
    }
}
