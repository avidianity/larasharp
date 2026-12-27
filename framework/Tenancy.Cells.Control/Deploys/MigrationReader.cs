using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Migrations;
using Larasharp.Framework.Tenancy.Servers;

namespace Larasharp.Framework.Tenancy.Deploys;

/// <summary>Reads from a database what the check of the migrations needs. A cell can replace everything there, so nothing of it runs.</summary>
internal sealed class MigrationReader(IDatabaseManager manager)
{
    /// <summary>Reads the applied migrations, in the order in which they ran. A new database has none.</summary>
    /// <exception cref="TenancyException">The table is not the one of the migration runner.</exception>
    internal Task<IReadOnlyList<AppliedMigration>> ReadAppliedAsync(PostgresConnectionOptions options, CancellationToken cancellationToken) =>
        UseAsync<IReadOnlyList<AppliedMigration>>(options, async sql => await FindTableAsync(sql, cancellationToken).ConfigureAwait(false) switch
        {
            null => [],
            { IsPlain: true } => await sql.ListAsync(
                "read_migrations", static reader => new AppliedMigration(reader.GetString(0), reader.GetString(1), reader.GetInt32(2)), cancellationToken).ConfigureAwait(false),
            _ => throw new TenancyException(
                $"The table 'public.migrations' of database '{options.Database}' is not an ordinary table, so the control tool does not read it. Somebody replaced it."),
        }, cancellationToken);

    /// <summary>Reads what exists in the database, as the migration runner sees it.</summary>
    /// <param name="options">The database.</param>
    /// <param name="login">The login of the runner, or null for the one that owns the table of the applied migrations.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    /// <exception cref="TenancyException">The login or the database has a search path of its own.</exception>
    internal Task<Migrations.DatabaseFacts> ReadFactsAsync(PostgresConnectionOptions options, string? login, CancellationToken cancellationToken) =>
        UseAsync(options, async sql =>
        {
            var runner = login ?? (await FindTableAsync(sql, cancellationToken).ConfigureAwait(false))?.Owner ?? options.Username;
            if ((await sql.ListAsync("has_search_path", static reader => reader.GetBoolean(0), cancellationToken, ("login", runner)).ConfigureAwait(false)).Contains(true))
            {
                throw new TenancyException(
                    $"The login '{runner}' or the database '{options.Database}' has a 'search_path' of its own, so the check does not know which table a name without a schema means. Remove it with 'alter role' or 'alter database', and 'reset search_path'.");
            }

            return RunnerPath.Apply(await new CatalogReader(sql).ReadAsync(cancellationToken).ConfigureAwait(false), runner);
        }, cancellationToken);

    private async Task<T> UseAsync<T>(PostgresConnectionOptions options, Func<EmbeddedSql, Task<T>> read, CancellationToken cancellationToken)
    {
        var database = SafeDatabaseReader.Open(manager, options);
        await using var lifetime = database.ConfigureAwait(false);
        return await database.TransactionAsync(_ => read(ControlSql.On(database)), cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private static async Task<MigrationTable?> FindTableAsync(EmbeddedSql sql, CancellationToken cancellationToken) =>
        (await sql.ListAsync("find_migrations", static reader => new MigrationTable(reader.GetBoolean(0), reader.GetString(1)), cancellationToken).ConfigureAwait(false))
            .FirstOrDefault();

    private sealed record MigrationTable(bool IsPlain, string Owner);
}
