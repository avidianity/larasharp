using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Databases;
using Npgsql;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Tenancy.Servers;

/// <summary>Compares one PostgreSQL server with what the central database expects there. Its connections can only read.</summary>
internal sealed class DatabaseServerCheck(IDatabaseManager manager, ControlDatabase central)
{
    private static readonly string[] ForeignObjects = ["list_foreign_tables", "list_foreign_routines", "list_foreign_types"];

    /// <summary>Finds the problems. When the server stops answering, it returns what it found until then.</summary>
    /// <param name="server">The server with everything that must be on it.</param>
    /// <param name="cellLogins">The logins of all cells.</param>
    /// <param name="cancellationToken">Stops the check.</param>
    internal async Task<List<string>> FindProblemsAsync(ServerContent server, IReadOnlySet<string> cellLogins, CancellationToken cancellationToken)
    {
        List<string> problems = [];
        try
        {
            await AddProblemsAsync(problems, server, cellLogins, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && central.Explain(error) is { } reason)
        {
            problems.Add($"The check of server '{server.Address}' is not complete. {reason}");
        }

        return problems;
    }

    private async Task AddProblemsAsync(
        List<string> problems, ServerContent server, IReadOnlySet<string> cellLogins, CancellationToken cancellationToken)
    {
        Dictionary<string, string> logins = new(StringComparer.Ordinal);
        Dictionary<string, DatabaseFacts> databases;
        var connection = Open(server.Options);
        await using (connection.ConfigureAwait(false))
        {
            foreach (var cell in server.Cells)
            {
                if (await CellLoginCheck.FindProblemAsync(connection, cell, cancellationToken).ConfigureAwait(false) is { } problem)
                    problems.Add(problem);
                else
                    logins.Add(cell.Name, cell.DatabaseLogin!);
            }

            var names = server.Tenants.Select(static tenant => tenant.Database).Concat(server.Copies.Select(static copy => copy.Database));
            databases = (await DatabaseFacts.ListAsync(ControlSql.On(connection), names, cancellationToken).ConfigureAwait(false))
                .ToDictionary(static database => database.Name, StringComparer.Ordinal);
        }

        problems.AddRange(server.Copies.Where(copy => databases.ContainsKey(copy.Database)).Select(copy =>
            $"Server '{server.Address}' still has the old copy '{copy.Database}' of tenant '{copy.Tenant}'."));
        foreach (var tenant in server.Tenants)
        {
            if (!databases.TryGetValue(tenant.Database, out var database))
                problems.Add($"Tenant '{tenant.Code}' has no database. Server '{server.Address}' does not have '{tenant.Database}'.");
            else if (!tenant.IsMoving && logins.TryGetValue(tenant.Cell!, out var login))
            {
                problems.AddRange(database.FindProblems(tenant.Code, login, cellLogins));
                if (database.IsOpen)
                    await AddContentProblemsAsync(problems, server.Options with { Database = tenant.Database }, tenant, login, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The name of a role cannot be a parameter. It is quoted.")]
    private async Task AddContentProblemsAsync(
        List<string> problems, DatabaseConnectionOptions options, CheckedTenant tenant, string login, CancellationToken cancellationToken)
    {
        var database = Open(options);
        await using var lifetime = database.ConfigureAwait(false);
        try
        {
            // The cell sees the database with this role, so the answers are about its rights.
            await database.TransactionAsync(async _ =>
            {
                await database.ExecuteAsync(SqlQuery.Raw($"set local role {database.Driver.QuoteIdentifier(login)}"), cancellationToken).ConfigureAwait(false);
                var tenancy = TenantSql.On(database);
                if (!await tenancy.IsTrueAsync("owner_exists", cancellationToken).ConfigureAwait(false)
                    || await tenancy.ListAsync("read_owner", static reader => reader.Get<Guid>(0), cancellationToken).ConfigureAwait(false) is not [var owner]
                    || owner != tenant.Id)
                    problems.Add($"Database '{tenant.Database}' does not have the mark of tenant '{tenant.Code}', so it can be the database of somebody else.");
                if (!await ControlSql.On(database).IsTrueAsync("has_schema_rights", cancellationToken).ConfigureAwait(false))
                    problems.Add($"The login '{login}' needs the rights usage and create on the schema public of database '{tenant.Database}'.");
                foreach (var name in ForeignObjects)
                {
                    problems.AddRange((await CellsSql.On(database).ListAsync(name, static reader => reader.GetString(0), cancellationToken).ConfigureAwait(false))
                        .Select(statement => $"Database '{tenant.Database}' has an object of another login. Run there: {statement}"));
                }
            }, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException error) when (!error.SqlState.StartsWith("57P", StringComparison.Ordinal))
        {
            problems.Add($"The check of database '{tenant.Database}' is not complete. {central.Explain(error)}");
        }
    }

    /// <summary>Opens a connection that cannot write, and that gives up soon when the server does not answer.</summary>
    private DatabaseConnection Open(DatabaseConnectionOptions options)
    {
        var address = new NpgsqlConnectionStringBuilder(PostgresDatabaseDriver.BuildConnectionString(options, readOnly: false))
        {
            Pooling = false,
            Timeout = 5,
            CommandTimeout = 10,
            Options = "-c default_transaction_read_only=on",
        };
        return manager.CreateConnection(DatabaseConnectionOptions.FromConnectionString(options.Name, options.Driver, address.ConnectionString));
    }
}
