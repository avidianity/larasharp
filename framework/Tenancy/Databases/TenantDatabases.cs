using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Creates, migrates, and seeds the databases of tenants. Every step can run again after a stop.</summary>
internal sealed class TenantDatabases(
    TenantConnections connections,
    TenancyManager tenancy,
    TenantSeeders seeders,
    PackageSqlFiles files,
    IServiceProvider provider,
    DatabaseOptions database,
    IHostEnvironment environment,
    TimeProvider time)
{
    private const string SeedCommand = "db:seed";

    internal void EnsureSupported() => connections.EnsureSupported();

    /// <summary>Creates the database when it is missing, and marks it as the property of the tenant.</summary>
    internal async Task CreateAsync(Tenant tenant, CancellationToken cancellationToken)
    {
        await connections.CreateIfMissingAsync(tenant, cancellationToken).ConfigureAwait(false);
        await tenancy.RunAsync(tenant, async services =>
        {
            var connection = ConnectionOf(services);
            await connection.Driver.Migrations.EnsureDatabaseAsync(connection, cancellationToken).ConfigureAwait(false);
            await connection.TransactionAsync(_ => ClaimAsync(connection, tenant, cancellationToken), cancellationToken: cancellationToken).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    /// <summary>Runs a migration or seed command inside the tenant, with the options and guards of <see cref="MigrationCommand"/>.</summary>
    internal Task<string> RunAsync(Tenant tenant, string[] arguments, CancellationToken cancellationToken) =>
        tenancy.RunAsync(tenant, async services =>
        {
            var connection = ConnectionOf(services);
            await EnsureOwnedAsync(connection, tenant, cancellationToken).ConfigureAwait(false);
            return await RunAsync(connection, arguments, cancellationToken).ConfigureAwait(false);
        });

    /// <summary>Seeds a new database once. The rows and the note that they exist commit together.</summary>
    internal Task SeedOnceAsync(Tenant tenant, CancellationToken cancellationToken) => tenancy.RunAsync(tenant, services =>
    {
        var connection = ConnectionOf(services);
        var sql = files.On(TenantSql.Package, connection);
        return connection.TransactionAsync(async _ =>
        {
            if (await ReadOwnerAsync(sql, cancellationToken).ConfigureAwait(false) is { Seeded: true })
                return;
            await RunAsync(connection, [SeedCommand, "--force"], cancellationToken).ConfigureAwait(false);
            await sql.ExecuteAsync("mark_seeded", cancellationToken, ("tenant_id", tenant.Id), ("now", time.GetUtcNow())).ConfigureAwait(false);
        }, cancellationToken: cancellationToken);
    });

    private static DatabaseConnection ConnectionOf(IServiceProvider services) => services.GetRequiredService<TenantDatabaseConnection>().Owned;

    private async Task ClaimAsync(DatabaseConnection connection, Tenant tenant, CancellationToken cancellationToken)
    {
        var sql = files.On(TenantSql.Package, connection);
        if (await ReadOwnerAsync(sql, cancellationToken).ConfigureAwait(false) is { } owner)
        {
            if (owner.TenantId != tenant.Id)
                throw Foreign(tenant);
            return;
        }

        if (!await IsTrueAsync(sql, "is_empty", cancellationToken).ConfigureAwait(false))
            throw Foreign(tenant);
        await sql.ExecuteAsync("create_owner", cancellationToken).ConfigureAwait(false);
        await sql.ExecuteAsync("insert_owner", cancellationToken, ("tenant_id", tenant.Id)).ConfigureAwait(false);
    }

    /// <summary>Refuses a lost or foreign database, because a migration would create an empty one in its place.</summary>
    private async Task EnsureOwnedAsync(DatabaseConnection connection, Tenant tenant, CancellationToken cancellationToken)
    {
        var owner = await connections.NameMissingAsync(ReadOwnerAsync(files.On(TenantSql.Package, connection), cancellationToken), tenant).ConfigureAwait(false);
        if (owner?.TenantId != tenant.Id)
            throw Foreign(tenant);
    }

    private static async Task<DatabaseOwner?> ReadOwnerAsync(EmbeddedSql sql, CancellationToken cancellationToken) =>
        await IsTrueAsync(sql, "owner_exists", cancellationToken).ConfigureAwait(false)
            ? await sql.FirstAsync("read_owner", static reader => new DatabaseOwner(reader.Get<Guid>(0), reader.GetBoolean(1)), cancellationToken).ConfigureAwait(false)
            : null;

    private static async Task<bool> IsTrueAsync(EmbeddedSql sql, string name, CancellationToken cancellationToken) =>
        (await sql.ListAsync(name, static reader => reader.GetBoolean(0), cancellationToken).ConfigureAwait(false)).Single();

    private static InvalidOperationException Foreign(Tenant tenant) => MigrationFailure.MarkSafe(new InvalidOperationException(
        $"Database '{tenant.DatabaseName}' exists and does not belong to tenant '{tenant.Code}'."));

    private Task<string> RunAsync(DatabaseConnection connection, string[] arguments, CancellationToken cancellationToken) =>
        MigrationCommand.RunAsync(
            arguments,
            connection,
            provider.RequireSettings<AppOptions>().Environment,
            Path.Combine(environment.ContentRootPath, "database", "tenant"),
            MigrationOptions.Default with { RequireHistoryTriggers = database.RequireHistoryTriggers },
            seeders.All,
            cancellationToken);

    private sealed record DatabaseOwner(Guid TenantId, bool Seeded);
}
