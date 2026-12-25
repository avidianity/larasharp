using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Servers;

/// <summary>Compares the central database with itself and with each PostgreSQL server, and changes nothing.</summary>
internal sealed class ServerCheck(ControlDatabase central, ControlSettings settings, DatabaseServerCheck databases)
{
    internal async Task<IReadOnlyList<string>> FindProblemsAsync(CancellationToken cancellationToken)
    {
        var sql = central.Sql;
        var cells = await CellRow.ListAsync(sql, cancellationToken).ConfigureAwait(false);
        var tenants = await CheckedTenant.ListAsync(sql, cancellationToken).ConfigureAwait(false);
        var copies = await OldCopy.ListAsync(sql, cancellationToken).ConfigureAwait(false);
        List<string> problems =
        [
            .. CentralCheck.FindLostTenants(tenants, cells),
            .. CentralCheck.FindMissingKeys(cells),
            .. await CentralCheck.FindLostJobsAsync(sql, cancellationToken).ConfigureAwait(false),
        ];
        var servers = Sort(cells, tenants, copies, problems);
        var cellLogins = cells.Select(static cell => cell.DatabaseLogin).OfType<string>().ToHashSet(StringComparer.Ordinal);

        // One silent server must not keep the others waiting.
        var found = await Task.WhenAll(servers.Select(server => databases.FindProblemsAsync(server, cellLogins, cancellationToken))).ConfigureAwait(false);
        return [.. problems, .. found.SelectMany(static server => server)];
    }

    /// <summary>
    /// Sorts everything by server. The central database can name one server in two ways, so only the address of its login counts.
    /// Otherwise the database that a tenant uses could look like an old copy.
    /// </summary>
    private Dictionary<string, ServerContent>.ValueCollection Sort(
        IReadOnlyList<CellRow> cells, IReadOnlyList<CheckedTenant> tenants, IReadOnlyList<OldCopy> copies, List<string> problems)
    {
        Dictionary<string, ServerContent> servers = new(StringComparer.OrdinalIgnoreCase);
        var unknown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tenantsOf = tenants.ToLookup(static tenant => tenant.Cell, StringComparer.Ordinal);
        foreach (var cell in cells.Where(static cell => cell.Status is "active" or "draining"))
        {
            if (Find(cell.DatabaseServer) is not { } server)
                continue;
            server.Cells.Add(cell);
            // The operator already knows that an unfinished tenant can have no database.
            server.Tenants.AddRange(tenantsOf[cell.Name].Where(static tenant => tenant.Status != TenantStatus.Provisioning));
        }

        // Two moves can leave the same database.
        foreach (var copy in copies.Distinct())
        {
            if (Find(copy.Server) is { } server && server.Tenants.TrueForAll(tenant => tenant.Database != copy.Database))
                server.Copies.Add(copy);
        }

        return servers.Values;

        ServerContent? Find(string? address)
        {
            try
            {
                var content = new ServerContent(settings.Servers.Open(address));
                return servers.TryGetValue(content.Address, out var known) ? known : servers[content.Address] = content;
            }
            catch (TenancyException error)
            {
                if (unknown.Add(address!))
                    problems.Add(error.Message);
                return null;
            }
        }
    }
}
