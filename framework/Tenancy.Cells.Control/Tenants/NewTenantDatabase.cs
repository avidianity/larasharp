using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Databases;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Operations;
using Larasharp.Framework.Tenancy.Servers;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Tenancy.Tenants;

/// <summary>
/// Creates and drops the database of a new tenant. The control login owns the database, and the login of the cell owns only what is in it.
/// So the cell cannot open a database that a move closed.
/// </summary>
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Names cannot be parameters. Each one is quoted.")]
internal sealed class NewTenantDatabase(IDatabaseManager manager, ControlSettings settings)
{
    /// <summary>Returns why the control tool cannot give a database to the login of the cell, or null.</summary>
    internal async Task<string?> FindWrongLoginAsync(CellRow cell, CancellationToken cancellationToken)
    {
        var server = Open(cell);
        await using var lifetime = server.ConfigureAwait(false);
        return await CellLoginCheck.FindProblemAsync(server, cell, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Creates what is missing. The database is closed until PUBLIC has no rights on it, and the cell gets its rights last.</summary>
    internal async Task CreateAsync(NewTenantRow tenant, CellRow cell, OperationRun run, CancellationToken cancellationToken)
    {
        var server = Open(cell);
        await using var lifetime = server.ConfigureAwait(false);
        var name = Quote(server, tenant.DatabaseName);
        if (await IsOpenAsync(server, tenant, cancellationToken).ConfigureAwait(false) is null)
        {
            await run.StepAsync($"create database '{tenant.DatabaseName}'", cancellationToken).ConfigureAwait(false);
            await server.ExecuteAsync(SqlQuery.Raw($"create database {name} allow_connections false"), cancellationToken).ConfigureAwait(false);
        }

        await run.StepAsync($"take the public rights from database '{tenant.DatabaseName}'", cancellationToken).ConfigureAwait(false);
        // A new database has no list of rights. So a late run of this statement never opens a database that a move closed.
        await server.ExecuteAsync(SqlQuery.Raw($"""
            do $$ begin
                if exists (select from pg_database where datname = '{TenantDatabaseName.Validate(tenant.DatabaseName)}' and datacl is null and not datallowconn) then
                    revoke all on database {name} from public;
                    alter database {name} allow_connections true;
                end if;
            end $$
            """), cancellationToken).ConfigureAwait(false);
        await run.StepAsync($"give database '{tenant.DatabaseName}' to the login '{cell.DatabaseLogin}'", cancellationToken).ConfigureAwait(false);
        await GiveAsync(tenant, cell, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Refuses a database with data that does not belong to the tenant. A missing database is fine.</summary>
    internal async Task RequireOwnAsync(NewTenantRow tenant, CellRow cell, CancellationToken cancellationToken)
    {
        var server = Open(cell);
        await using var lifetime = server.ConfigureAwait(false);
        if (await IsOpenAsync(server, tenant, cancellationToken).ConfigureAwait(false) is not true)
            return;
        var database = Open(cell, tenant.DatabaseName);
        await using var databaseLifetime = database.ConfigureAwait(false);
        await IsClaimedAsync(TenantSql.On(database), tenant, cancellationToken).ConfigureAwait(false);
    }

    internal async Task DropAsync(NewTenantRow tenant, CellRow cell, OperationRun run, CancellationToken cancellationToken)
    {
        var server = Open(cell);
        await using var lifetime = server.ConfigureAwait(false);
        await run.StepAsync($"drop database '{tenant.DatabaseName}'", cancellationToken).ConfigureAwait(false);
        await server.ExecuteAsync(SqlQuery.Raw($"drop database if exists {Quote(server, tenant.DatabaseName)} with (force)"), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes the owner that <c>tenant:create</c> of the cell looks for, together with all rights. So the cell cannot start before they are complete.
    /// The login may create schemas, as the history migration does. It still cannot open a closed database, because it does not own it.
    /// </summary>
    private async Task GiveAsync(NewTenantRow tenant, CellRow cell, CancellationToken cancellationToken)
    {
        var database = Open(cell, tenant.DatabaseName);
        await using var lifetime = database.ConfigureAwait(false);
        await database.TransactionAsync(async _ =>
        {
            var sql = TenantSql.On(database);
            if (await IsClaimedAsync(sql, tenant, cancellationToken).ConfigureAwait(false))
                return;
            await sql.ExecuteAsync("create_owner", cancellationToken).ConfigureAwait(false);
            await sql.ExecuteAsync("insert_owner", cancellationToken, ("tenant_id", tenant.Id)).ConfigureAwait(false);
            var login = Quote(database, cell.DatabaseLogin!);
            await database.ExecuteAsync(SqlQuery.Raw($"""
                alter schema framework owner to {login};
                alter table framework.tenant_owner owner to {login};
                grant usage, create on schema public to {login};
                grant connect, create on database {Quote(database, tenant.DatabaseName)} to {login}
                """), cancellationToken).ConfigureAwait(false);
        }, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Returns whether the database has the mark of the tenant. It is false for an empty one.</summary>
    /// <exception cref="TenancyException">The database has something else in it.</exception>
    private static async Task<bool> IsClaimedAsync(EmbeddedSql sql, NewTenantRow tenant, CancellationToken cancellationToken)
    {
        var isClaimed = await sql.IsTrueAsync("owner_exists", cancellationToken).ConfigureAwait(false);
        var isOwn = isClaimed
            ? await sql.ListAsync("read_owner", static reader => reader.Get<Guid>(0), cancellationToken).ConfigureAwait(false) is [var owner] && owner == tenant.Id
            : await sql.IsTrueAsync("is_empty", cancellationToken).ConfigureAwait(false);
        return isOwn
            ? isClaimed
            : throw new TenancyException(
                $"Database '{tenant.DatabaseName}' has data that does not belong to tenant '{tenant.Code}', so the control tool does not change it. Move this data to another database, and then try again.");
    }

    /// <summary>Returns whether the database accepts connections, or null when it does not exist.</summary>
    private static async Task<bool?> IsOpenAsync(DatabaseConnection server, NewTenantRow tenant, CancellationToken cancellationToken) =>
        await ControlSql.On(server).ListAsync(
            "find_new_database", static reader => reader.GetBoolean(0), cancellationToken, ("name", tenant.DatabaseName)).ConfigureAwait(false) is [var isOpen]
            ? isOpen
            : null;

    private DatabaseConnection Open(CellRow cell, string database = "postgres") =>
        manager.CreateConnection(settings.Servers.Open(cell.DatabaseServer, database) with { MaxPoolSize = 1 });

    private static string Quote(DatabaseConnection connection, string name) => connection.Driver.QuoteIdentifier(name);
}
