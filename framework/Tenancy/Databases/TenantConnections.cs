using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Derives the connection settings of tenant databases from the central settings.</summary>
internal sealed class TenantConnections(IDatabaseManager manager, TenancyOptions options)
{
    private static readonly string QueryDirectory = Path.Combine(AppContext.BaseDirectory, "database", "tenant");

    /// <summary>Gets a value indicating whether tenant databases are on the server of the central database.</summary>
    private bool IsCentralServer => options.DatabaseHost is null && options.DatabasePort is null;

    /// <summary>Gets the host and port of the server of the tenant databases, or null when it is the server of the central database.</summary>
    internal string? Server => IsCentralServer
        ? null
        : Databases.ForDatabase(manager.CentralOptions, new DatabaseTarget("_", options.DatabaseHost, options.DatabasePort)).Server;

    internal DatabaseConnection Open(Tenant tenant) => manager.CreateConnection(Settings(tenant), QueryDirectory);

    internal DatabaseConnectionOptions Settings(Tenant tenant) =>
        Databases.ForDatabase(manager.CentralOptions with { Name = $"tenant:{tenant.Code}" }, TargetOf(tenant));

    internal Task CreateIfMissingAsync(Tenant tenant, CancellationToken cancellationToken) =>
        Databases.CreateIfMissingAsync(manager.CentralOptions with { Name = "tenancy" }, TargetOf(tenant), cancellationToken);

    internal void EnsureSupported() => _ = Databases;

    internal bool IsMissingDatabase(Exception error, Tenant tenant) =>
        Driver is IDatabaseServer server && server.IsMissingDatabase(error, tenant.DatabaseName);

    internal async Task<T> NameMissingAsync<T>(Task<T> work, Tenant tenant)
    {
        try
        {
            return await work.ConfigureAwait(false);
        }
        catch (Exception error) when (IsMissingDatabase(error, tenant))
        {
            throw new TenancyException(
                $"Database '{tenant.DatabaseName}' of tenant '{tenant.Code}' does not exist. Restore it from a backup.", error);
        }
    }

    private IDatabaseDriver Driver => manager.CentralConnection().Driver;

    private IDatabaseServer Databases => Driver as IDatabaseServer
        ?? throw new TenancyException($"One database per tenant is not supported by the database driver '{Driver.Name}'.");

    private DatabaseTarget TargetOf(Tenant tenant) => new(
        TenantDatabaseName.Validate(tenant.DatabaseName),
        options.DatabaseHost,
        options.DatabasePort,
        options.DatabaseUsername,
        options.DatabasePassword,
        options.DatabaseMaxPoolSize);
}
