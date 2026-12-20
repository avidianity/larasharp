using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

namespace Larasharp.Framework.Database;

public sealed class DatabaseServiceProvider(ApplicationOptions options) : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        if (!options.DatabaseConfigured)
            return;
        services.AddSingleton(_ => NpgsqlDataSource.Create(ConnectionString(options)));
        if (options.App.Environment == "production" || options.Cache.Store == "database" || options.Queue.Connection == "database")
            services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database", timeout: TimeSpan.FromSeconds(5));
    }

    public static string ConnectionString(ApplicationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.DatabaseConfigured)
            throw new InvalidDataException("DB_PASSWORD");
        var database = options.Database;
        return new NpgsqlConnectionStringBuilder
        {
            Host = database.Host, Port = database.Port, Database = database.Database,
            Username = database.Username, Password = database.Password.Reveal(),
        }.ConnectionString;
    }

    private sealed class DatabaseHealthCheck(NpgsqlDataSource database) : IHealthCheck
    {
        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
        {
            var connection = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using (connection.ConfigureAwait(false))
            {
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT 1";
                await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            }

            return HealthCheckResult.Healthy();
        }
    }
}
