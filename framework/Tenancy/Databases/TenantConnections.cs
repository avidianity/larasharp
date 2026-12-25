using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using System.Globalization;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Derives the connection settings of tenant databases from the central settings.</summary>
internal sealed class TenantConnections(IDatabaseManager manager, ApplicationOptions application, TenancyOptions options, IHostEnvironment environment)
{
    private const string MaintenanceDatabase = "postgres";
    private static readonly string QueryDirectory = Path.Combine(AppContext.BaseDirectory, "database", "tenant");

    /// <summary>Gets a value indicating whether tenant databases are on the server of the central database.</summary>
    private bool IsCentralServer => options.DatabaseHost is null && options.DatabasePort is null;

    /// <summary>Gets the host and port of the server of the tenant databases, or null when it is the server of the central database.</summary>
    internal string? Server => IsCentralServer
        ? null
        : string.Create(CultureInfo.InvariantCulture, $"{options.DatabaseHost ?? application.Database.Host}:{options.DatabasePort ?? application.Database.Port}");

    internal bool IsSqlite => application.Database.Driver == "sqlite";

    internal DatabaseConnection Open(Tenant tenant) => manager.CreateConnection(Settings(tenant), QueryDirectory);

    /// <summary>Opens the server of the tenant databases, on a database that always exists.</summary>
    internal DatabaseConnection OpenServer() =>
        manager.CreateConnection(Postgres(
            "tenancy",
            IsCentralServer ? application.Database.Database : MaintenanceDatabase,
            maxPoolSize: 1));

    internal DatabaseConnectionOptions Settings(Tenant tenant)
    {
        var name = $"tenant:{tenant.Code}";
        var database = TenantDatabaseName.Validate(tenant.DatabaseName);
        return IsSqlite ? Sqlite(name, database) : Postgres(name, database, options.DatabaseMaxPoolSize);
    }

    private DatabaseConnectionOptions Sqlite(string name, string database) =>
        DatabaseConnectionOptions.FromOptions(application.Database, name) with
        {
            Database = Path.Combine(environment.ContentRootPath, options.SqliteDirectory, database + ".sqlite"),
            BasePath = environment.ContentRootPath,
        };

    private DatabaseConnectionOptions Postgres(string name, string database, int maxPoolSize)
    {
        var central = application.Database;
        if (central.Driver != "pgsql")
            throw new InvalidOperationException($"Tenant databases support the pgsql and sqlite drivers, not '{central.Driver}'.");
        return DatabaseConnectionOptions.FromOptions(central, name) with
        {
            Host = options.DatabaseHost ?? central.Host,
            Port = options.DatabasePort ?? central.Port,
            Username = options.DatabaseUsername ?? central.Username,
            Password = options.DatabasePassword ?? central.Password,
            Database = database,
            MaxPoolSize = maxPoolSize,
            ReadHosts = IsCentralServer ? central.ReadHosts : [],
        };
    }
}
