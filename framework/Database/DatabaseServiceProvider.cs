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
            new DatabaseManager(provider, DatabaseConnectionOptions.FromOptions(options.Database)));
        services.AddSingleton<IDatabaseManager>(provider => provider.GetRequiredService<DatabaseManager>());
        services.AddSingleton<IDatabaseConnection>(provider => provider.GetRequiredService<IDatabaseManager>().Connection());
        if (options.Database.Driver == "pgsql")
            services.AddSingleton(provider => (NpgsqlDataSource)provider.GetRequiredService<IDatabaseConnection>().WriteSource);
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

    private sealed class DatabaseHealthCheck(IDatabaseConnection database) : IHealthCheck
    {
        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
        {
            await database.ScalarAsync<int>(SqlQuery.Raw("SELECT 1"), cancellationToken).ConfigureAwait(false);
            return HealthCheckResult.Healthy();
        }
    }
}
