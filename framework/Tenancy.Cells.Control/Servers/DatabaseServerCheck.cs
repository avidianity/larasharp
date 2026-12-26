using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Central;
using Npgsql;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Tenancy.Servers;

/// <summary>Compares one PostgreSQL server with what the central database expects there. Its connections can only read.</summary>
internal sealed class DatabaseServerCheck(IDatabaseManager manager, ControlDatabase central, TimeProvider time)
{
    private const int LimitMinutes = 2;
    private static readonly string[] ForeignObjects = ["list_foreign_tables", "list_foreign_routines", "list_foreign_types"];

    /// <summary>Finds the problems. When the server stops answering or is too slow, it returns what it found until then.</summary>
    /// <param name="server">The server with everything that must be on it.</param>
    /// <param name="cellLogins">The logins of all cells.</param>
    /// <param name="cancellationToken">Stops the check.</param>
    internal async Task<List<string>> FindProblemsAsync(ServerContent server, IReadOnlySet<string> cellLogins, CancellationToken cancellationToken)
    {
        List<string> problems = [];
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(LimitMinutes), time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, cancellationToken);
        try
        {
            await AddProblemsAsync(problems, server, cellLogins, either.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (limit.IsCancellationRequested && !cancellationToken.IsCancellationRequested
            && (error is OperationCanceledException || central.Explain(error) is not null))
        {
            // The driver can report the end of the time as a connection that failed.
            problems.Add($"The check of server '{server.Address}' is not complete, because it took longer than {LimitMinutes} minutes.");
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
        List<(string Name, string? Problem)> shared;
        var connection = SafeDatabaseReader.Open(manager, server.Options);
        await using (connection.ConfigureAwait(false))
        {
            foreach (var cell in server.Cells)
            {
                if (await CellLoginCheck.FindProblemAsync(connection, cell, cancellationToken).ConfigureAwait(false) is { } problem)
                    problems.Add(problem);
                else
                    logins.Add(cell.Name, cell.DatabaseLogin!);
            }

            var sql = ControlSql.On(connection);
            var names = server.Tenants.Select(static tenant => tenant.Database).Concat(server.Copies.Select(static copy => copy.Database));
            databases = (await DatabaseFacts.ListAsync(sql, names, cellLogins, cancellationToken).ConfigureAwait(false))
                .ToDictionary(static database => database.Name, StringComparer.Ordinal);
            shared = await SharedDatabaseCheck.ListOpenAsync(sql, server.Address, server.SharedDatabases, cancellationToken).ConfigureAwait(false);
        }

        problems.AddRange(shared.Select(static database => database.Problem).OfType<string>());
        foreach (var (name, _) in shared.Where(static database => database.Problem is null))
        {
            await VisitAsync(problems, server, name, async database => problems.AddRange(
                await SharedDatabaseCheck.FindProblemsAsync(ControlSql.On(database), server.Address, name, cellLogins, cancellationToken).ConfigureAwait(false))).ConfigureAwait(false);
        }

        problems.AddRange(server.Copies.Where(copy => databases.ContainsKey(copy.Database)).Select(copy =>
            $"Server '{server.Address}' still has the old copy '{copy.Database}' of tenant '{copy.Tenant}'."));
        foreach (var tenant in server.Tenants)
        {
            if (!databases.TryGetValue(tenant.Database, out var facts))
                problems.Add($"Tenant '{tenant.Code}' has no database. Server '{server.Address}' does not have '{tenant.Database}'.");
            else if (!tenant.IsMoving && logins.TryGetValue(tenant.Cell!, out var login))
            {
                problems.AddRange(facts.FindProblems(tenant.Code, login));
                if (!facts.IsOpen || facts.IsHalfDropped)
                    continue;
                await VisitAsync(problems, server, tenant.Database, async database =>
                {
                    await AddWrongRightsAsync(problems, database, tenant, login, cancellationToken).ConfigureAwait(false);
                    if (await SafeDatabaseReader.FindMarkAsync(manager, server.Options with { Database = tenant.Database }, tenant.Id, cancellationToken).ConfigureAwait(false) != TenantMark.Own)
                        problems.Add($"Database '{tenant.Database}' does not have the mark of tenant '{tenant.Code}', so it can be the database of somebody else.");
                }).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Looks into one database. A lock or a refusal there does not hide the problems of the other databases.</summary>
    private async Task VisitAsync(List<string> problems, ServerContent server, string name, Func<DatabaseConnection, Task> addProblems)
    {
        var database = SafeDatabaseReader.Open(manager, server.Options with { Database = name });
        await using var lifetime = database.ConfigureAwait(false);
        try
        {
            await addProblems(database).ConfigureAwait(false);
        }
        catch (PostgresException error) when (error.SqlState is PostgresErrorCodes.LockNotAvailable or PostgresErrorCodes.QueryCanceled)
        {
            problems.Add($"The check of database '{name}' is not complete, because it waited too long, for example for a lock of another program. Run the check again.");
        }
        catch (PostgresException error) when (!error.SqlState.StartsWith("57P", StringComparison.Ordinal))
        {
            problems.Add($"The check of database '{name}' is not complete. {central.Explain(error)}");
        }
    }

    /// <summary>Asks with the role of the cell, so the answers are about its rights. They come only from the catalog.</summary>
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The name of a role cannot be a parameter. It is quoted.")]
    private static Task AddWrongRightsAsync(
        List<string> problems, DatabaseConnection database, CheckedTenant tenant, string login, CancellationToken cancellationToken) =>
        database.TransactionAsync(async _ =>
        {
            await database.ExecuteAsync(SqlQuery.Raw($"set local role {database.Driver.QuoteIdentifier(login)}"), cancellationToken).ConfigureAwait(false);
            if (!await ControlSql.On(database).IsTrueAsync("has_schema_rights", cancellationToken).ConfigureAwait(false))
                problems.Add($"The login '{login}' needs the rights usage and create on the schema public of database '{tenant.Database}'.");
            foreach (var name in ForeignObjects)
            {
                problems.AddRange((await CellsSql.On(database).ListAsync(name, static reader => reader.GetString(0), cancellationToken).ConfigureAwait(false))
                    .Select(statement => $"Database '{tenant.Database}' has an object of another login. Run there: {statement}"));
            }
        }, cancellationToken: cancellationToken);
}
