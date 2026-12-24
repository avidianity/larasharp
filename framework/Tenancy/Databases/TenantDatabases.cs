using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Npgsql;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Creates, migrates, and seeds the databases of tenants. Every step can run again after a stop.</summary>
internal sealed class TenantDatabases(
    TenantConnections connections,
    TenancyManager tenancy,
    TenantSeeders seeders,
    ApplicationOptions application,
    IHostEnvironment environment,
    TimeProvider time)
{
    private const string SeedCommand = "db:seed";

    /// <summary>Creates the database when it is missing, and marks it as the property of the tenant.</summary>
    internal async Task CreateAsync(Tenant tenant, CancellationToken cancellationToken)
    {
        if (!connections.IsSqlite)
            await CreatePostgresAsync(tenant, cancellationToken).ConfigureAwait(false);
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
        var sql = TenantSql.On(connection);
        return connection.TransactionAsync(async _ =>
        {
            if (await ReadOwnerAsync(sql, cancellationToken).ConfigureAwait(false) is { Seeded: true })
                return;
            await RunAsync(connection, [SeedCommand, "--force"], cancellationToken).ConfigureAwait(false);
            await sql.ExecuteAsync("mark_seeded", cancellationToken, ("tenant_id", tenant.Id), ("now", time.GetUtcNow())).ConfigureAwait(false);
        }, cancellationToken: cancellationToken);
    });

    private static DatabaseConnection ConnectionOf(IServiceProvider services) => services.GetRequiredService<TenantDatabaseConnection>().Owned;

    private static async Task ClaimAsync(DatabaseConnection connection, Tenant tenant, CancellationToken cancellationToken)
    {
        var sql = TenantSql.On(connection);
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
    private static async Task EnsureOwnedAsync(DatabaseConnection connection, Tenant tenant, CancellationToken cancellationToken)
    {
        DatabaseOwner? owner;
        try
        {
            owner = await ReadOwnerAsync(TenantSql.On(connection), cancellationToken).ConfigureAwait(false);
        }
        catch (FileNotFoundException error)
        {
            throw MigrationFailure.MarkSafe(new InvalidOperationException(
                $"Database '{tenant.DatabaseName}' of tenant '{tenant.Code}' does not exist. Restore it from a backup.", error));
        }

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
            application.App.Environment,
            Path.Combine(environment.ContentRootPath, "database", "tenant"),
            MigrationOptions.Default with { RequireHistoryTriggers = application.Database.RequireHistoryTriggers },
            seeders.All,
            cancellationToken);

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "A database name cannot be a parameter. It is validated against a fixed pattern and quoted.")]
    private async Task CreatePostgresAsync(Tenant tenant, CancellationToken cancellationToken)
    {
        var name = TenantDatabaseName.Validate(tenant.DatabaseName);
        var server = connections.OpenServer();
        await using var lifetime = server.ConfigureAwait(false);
        if (await server.OnWrite().ExistsAsync($"select 1 from pg_database where datname = {name}", cancellationToken).ConfigureAwait(false))
            return;
        try
        {
            await server.ExecuteAsync(SqlQuery.Raw($"create database {server.Driver.QuoteIdentifier(name)}"), cancellationToken).ConfigureAwait(false);
        }
        catch (DbException error) when (error.SqlState is PostgresErrorCodes.DuplicateDatabase or PostgresErrorCodes.UniqueViolation)
        {
            // Another server created it at the same moment. The owner check decides whether it is usable.
        }
    }

    private sealed record DatabaseOwner(Guid TenantId, bool Seeded);
}
