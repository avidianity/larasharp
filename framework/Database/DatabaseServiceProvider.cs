using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

namespace Larasharp.Framework.Database;

public sealed class DatabaseServiceProvider(ApplicationOptions options) : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        services.AddDatabaseDriver<PostgresDatabaseDriver>("pgsql");
        if (!options.DatabaseConfigured)
            return;
        services.AddSingleton(provider =>
        {
            var connectionOptions = DatabaseConnectionOptions.FromOptions(options.Database);
            if (string.IsNullOrWhiteSpace(connectionOptions.BasePath)
                && provider.GetService<IHostEnvironment>() is { ContentRootPath.Length: > 0 } env)
            {
                connectionOptions = connectionOptions with { BasePath = env.ContentRootPath };
            }
            return new DatabaseManager(provider, connectionOptions);
        });
        services.AddSingleton<IDatabaseManager>(provider => provider.GetRequiredService<DatabaseManager>());
        services.AddScoped<IDatabaseConnection>(provider =>
        {
            var connection = provider.GetRequiredService<IDatabaseManager>().CentralConnection();
            return connection is DatabaseConnection concrete ? concrete.CreateScope() : connection;
        });
        if (options.Database.Driver == "pgsql")
            services.AddSingleton(provider => (NpgsqlDataSource)provider.GetRequiredService<IDatabaseManager>().CentralConnection().WriteSource);
        if (options.App.Environment == "production" || options.Cache.Store == "database" || options.Queue.Connection == "database")
            services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database", timeout: TimeSpan.FromSeconds(5));
    }

    public static string ConnectionString(ApplicationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.DatabaseConfigured)
            throw new InvalidDataException("DB_PASSWORD");
        return PostgresDatabaseDriver.BuildConnectionString(DatabaseConnectionOptions.FromOptions(options.Database), readOnly: false);
    }

    private sealed class DatabaseHealthCheck(IDatabaseManager manager) : IHealthCheck
    {
        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
        {
            var connection = manager.CentralConnection();
            if (connection is DatabaseConnection concrete)
            {
                using var scoped = concrete.CreateScope();
                await scoped.OnWrite().ScalarAsync<int>(SqlQuery.Raw("SELECT 1"), cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await connection.OnWrite().ScalarAsync<int>(SqlQuery.Raw("SELECT 1"), cancellationToken).ConfigureAwait(false);
            }
            return HealthCheckResult.Healthy();
        }
    }
}
