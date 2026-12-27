using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using System.Globalization;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Derives the connection settings of tenant databases from the central settings.</summary>
internal sealed class TenantConnections(IDatabaseManager manager, ApplicationOptions application, TenancyOptions options, IHostEnvironment environment)
{
    private static readonly string QueryDirectory = Path.Combine(AppContext.BaseDirectory, "database", "tenant");

    /// <summary>Gets a value indicating whether tenant databases are on the server of the central database.</summary>
    private bool IsCentralServer => options.DatabaseHost is null && options.DatabasePort is null;

    /// <summary>Gets the host and port of the server of the tenant databases, or null when it is the server of the central database.</summary>
    internal string? Server => IsCentralServer
        ? null
        : string.Create(CultureInfo.InvariantCulture, $"{options.DatabaseHost ?? application.Database.Host}:{options.DatabasePort ?? application.Database.Port}");

    internal DatabaseConnection Open(Tenant tenant) => manager.CreateConnection(Settings(tenant), QueryDirectory);

    internal DatabaseConnectionOptions Settings(Tenant tenant) =>
        Databases.ForDatabase(manager.CentralOptions with { Name = $"tenant:{tenant.Code}" }, TargetOf(tenant));

    internal Task CreateIfMissingAsync(Tenant tenant, CancellationToken cancellationToken) =>
        Databases.CreateIfMissingAsync(manager.CentralOptions with { Name = "tenancy" }, TargetOf(tenant), cancellationToken);

    private IDatabaseDriver Driver => manager.CentralConnection().Driver;

    private IDatabaseServer Databases => Driver as IDatabaseServer
        ?? throw new InvalidOperationException($"The database driver '{Driver.Name}' cannot open a database for each tenant.");

    private DatabaseTarget TargetOf(Tenant tenant)
    {
        var name = TenantDatabaseName.Validate(tenant.DatabaseName);
        // A database that only this machine reaches is a file, so it needs a folder.
        return Driver.ReachOf(manager.CentralOptions) == StoreReach.Everywhere
            ? new DatabaseTarget(
                name, options.DatabaseHost, options.DatabasePort, options.DatabaseUsername, options.DatabasePassword, options.DatabaseMaxPoolSize)
            : new DatabaseTarget(Path.Combine(environment.ContentRootPath, options.SqliteDirectory, name + ".sqlite"));
    }
}
