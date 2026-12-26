using Larasharp.Framework.Tenancy.Cells;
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
            .. CentralCheck.FindReservedHostnames(tenants, settings.Tenancy),
            .. CentralCheck.FindMissingKeys(cells),
            .. await CentralCheck.FindLostJobsAsync(sql, cancellationToken).ConfigureAwait(false),
        ];
        var servers = AddCentral(Sort(cells, tenants, copies, problems));
        var cellLogins = cells.Select(static cell => cell.DatabaseLogin).OfType<string>().ToHashSet(StringComparer.Ordinal);

        // One silent server must not keep the others waiting.
        var found = await Task.WhenAll(servers.Select(server => databases.FindProblemsAsync(server, cellLogins, cancellationToken))).ConfigureAwait(false);
        return [.. problems, .. found.SelectMany(static server => server)];
    }

    /// <summary>Adds the server of the central database, which can have no tenants. Its login opens the central database.</summary>
    private List<ServerContent> AddCentral(IEnumerable<ServerContent> servers)
    {
        string[] usual = ["postgres", "template1"];
        var central = new ServerContent(settings.Servers.Open(null));
        central.SharedDatabases.AddRange([settings.Central.Database, .. usual]);
        List<ServerContent> all = [.. servers];
        foreach (var server in all.Where(server => !IsAt(server, central.Address)))
            server.SharedDatabases.AddRange(usual);
        return [.. all, central];
    }

    private static bool IsAt(ServerContent server, string address) => string.Equals(server.Address, address, StringComparison.OrdinalIgnoreCase);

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
        foreach (var cell in cells.Where(static cell => cell.Status is CellStatus.Active or CellStatus.Draining))
        {
            if (Find(cell.DatabaseServer) is not { } server)
                continue;
            server.Cells.Add(cell);
            // The operator already knows that an unfinished tenant can have no database.
            server.Tenants.AddRange(tenantsOf[cell.Name].Where(static tenant => tenant.Status != TenantStatus.Provisioning));
        }

        // Two moves can leave the same database, and a later move can bring a tenant back to it.
        var users = tenants.ToLookup(static tenant => tenant.Database, StringComparer.Ordinal);
        var addresses = cells.ToDictionary(static cell => cell.Name, cell => FindAddress(cell.DatabaseServer), StringComparer.Ordinal);
        foreach (var copy in copies.Distinct())
        {
            if (Find(copy.Server) is { } server && !users[copy.Database].Any(tenant => IsOn(server, tenant)))
                server.Copies.Add(copy);
        }

        return servers.Values;

        // Nobody may drop the only database of a tenant, so an unknown server counts too.
        bool IsOn(ServerContent server, CheckedTenant tenant) =>
            tenant.Cell is null || addresses[tenant.Cell] is not { } address || IsAt(server, address);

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

    private string? FindAddress(string? server)
    {
        try
        {
            return new ServerContent(settings.Servers.Open(server)).Address;
        }
        catch (TenancyException)
        {
            return null;
        }
    }
}
