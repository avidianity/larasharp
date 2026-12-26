using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Descriptions;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Migrations;
using Larasharp.Framework.Tenancy.Servers;
using Npgsql;
using System.Net.Sockets;

namespace Larasharp.Framework.Tenancy.Deploys;

/// <summary>Checks the pending migrations of a version in the central database and in each tenant database of a cell.</summary>
internal sealed class PendingMigrations(ControlDatabase central, ControlSettings settings, MigrationReader reader)
{
    internal async Task<IEnumerable<string>> FindProblemsAsync(
        CellRow cell,
        IReadOnlyList<CellRow> cells,
        MigrationLists described,
        RunningVersion runningCentral,
        RunningVersion runningTenant,
        CancellationToken cancellationToken)
    {
        var problems = new MigrationProblems();
        var used = cells.Where(static other => other.Status != CellStatus.Retired).ToDictionary(static other => other.Name, StringComparer.Ordinal);
        string[] lines = [.. used.Values.Select(static other => other.VersionLine)];
        var tenants = (await CheckedTenant.ListAsync(central.Sql, cancellationToken).ConfigureAwait(false))
            .Where(tenant => tenant.Cell is not null && used.ContainsKey(tenant.Cell)).ToList();

        await CheckAsync(
            [new Source("central", "the central database", settings.Central, IsNew: false, IsChecked: true)], login: null, described.Central, runningCentral).ConfigureAwait(false);
        await CheckAsync(
            [.. tenants.Select(tenant => new Source(
                tenant.Code, $"tenant '{tenant.Code}'", Open(used[tenant.Cell!], tenant), tenant.Status == TenantStatus.Provisioning, tenant.Cell == cell.Name))],
            cell.DatabaseLogin,
            described.Tenant,
            runningTenant).ConfigureAwait(false);
        return problems.All;

        DatabaseConnectionOptions? Open(CellRow owner, CheckedTenant tenant)
        {
            try
            {
                return settings.Servers.Open(owner.DatabaseServer, tenant.Database);
            }
            catch (TenancyException error)
            {
                problems.AddIncomplete($"tenant '{tenant.Code}'", error.Message);
                return null;
            }
        }

        async Task CheckAsync(IReadOnlyList<Source> sources, string? login, IReadOnlyList<DescribedMigration> files, RunningVersion running)
        {
            var databases = await ReadAsync(sources, problems, cancellationToken).ConfigureAwait(false);
            var applied = databases.ToDictionary(static pair => pair.Key.Name, static pair => pair.Value, StringComparer.Ordinal);
            await VisitAsync(databases.Keys.Where(source => source.IsChecked && !(source.IsNew && databases[source].Count == 0)), problems, async source =>
            {
                var facts = await reader.ReadFactsAsync(source.Options!, login, cancellationToken).ConfigureAwait(false);
                foreach (var problem in MigrationCheck.FindProblems(cell.VersionLine, lines, files, running, source.Name, applied, facts))
                    problems.Add(source.Owner, problem);
            }, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Reads which migrations each database has. One that a database of another cell has can be in use, so all of them count.</summary>
    private async Task<Dictionary<Source, IReadOnlyList<AppliedMigration>>> ReadAsync(
        IReadOnlyList<Source> sources, MigrationProblems problems, CancellationToken cancellationToken)
    {
        Dictionary<Source, IReadOnlyList<AppliedMigration>> databases = [];
        await VisitAsync(sources.Where(static source => source.Options is not null), problems, async source =>
        {
            try
            {
                var applied = await reader.ReadAppliedAsync(source.Options!, cancellationToken).ConfigureAwait(false);
                lock (databases)
                    databases.Add(source, applied);
            }
            catch (PostgresException error) when (source.IsNew && error.SqlState is PostgresErrorCodes.InvalidCatalogName or PostgresErrorCodes.ObjectNotInPrerequisiteState)
            {
                // The operation that creates the tenant has not opened its database yet, so no migration can have run there.
            }
        }, cancellationToken).ConfigureAwait(false);
        return databases;
    }

    /// <summary>Visits the servers at the same time, and the databases of one server one after the other. A server that does not answer is asked only once.</summary>
    private Task VisitAsync(IEnumerable<Source> sources, MigrationProblems problems, Func<Source, Task> work, CancellationToken cancellationToken) =>
        Task.WhenAll(sources.GroupBy(static source => $"{source.Options!.Host}:{source.Options.Port}", StringComparer.OrdinalIgnoreCase).Select(async server =>
        {
            foreach (var source in server)
            {
                try
                {
                    await work(source).ConfigureAwait(false);
                }
                catch (Exception error) when (!cancellationToken.IsCancellationRequested && Explain(source, error) is { } reason)
                {
                    problems.AddIncomplete(source.Owner, reason);
                    if (error is SocketException or NpgsqlException and not PostgresException)
                    {
                        problems.AddIncomplete($"all other databases on server '{server.Key}'", "The server did not answer.");
                        return;
                    }
                }
            }
        }));

    private string? Explain(Source source, Exception error) => error switch
    {
        PostgresException { SqlState: PostgresErrorCodes.InvalidCatalogName } => $"The database '{source.Options!.Database}' does not exist.",
        PostgresException { SqlState: PostgresErrorCodes.ObjectNotInPrerequisiteState } =>
            $"The database '{source.Options!.Database}' is closed, as during a move of its tenant. Finish the move, and run the check again.",
        PostgresException { SqlState: PostgresErrorCodes.QueryCanceled } => "The database needed too long for an answer. Run the check again.",
        _ => central.Explain(error),
    };

    /// <summary>A database to read.</summary>
    /// <param name="Name">The code of its tenant, or <c>central</c>.</param>
    /// <param name="Owner">Who uses it, for the operator.</param>
    /// <param name="Options">How to open it, or null when the control tool has no login for its server.</param>
    /// <param name="IsNew">Whether its tenant is not finished, so it can be empty or missing.</param>
    /// <param name="IsChecked">Whether the cell of the check uses it.</param>
    private sealed record Source(string Name, string Owner, DatabaseConnectionOptions? Options, bool IsNew, bool IsChecked);
}
