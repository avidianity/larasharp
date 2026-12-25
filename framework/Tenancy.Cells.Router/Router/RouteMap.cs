using Larasharp.Framework.Tenancy.Cells;

namespace Larasharp.Framework.Tenancy.Router;

/// <summary>All routes of one revision. It never changes, so requests read it without a lock.</summary>
internal sealed class RouteMap
{
    private readonly Dictionary<Guid, RoutedTenant> tenants = [];
    private readonly Dictionary<string, RoutedTenant> codes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RoutedTenant> hostnames = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RoutedTenant> keys = new(StringComparer.Ordinal);

    private RouteMap(Guid revision, string? defaultAddress, IReadOnlyCollection<string> unusable)
    {
        Revision = revision;
        DefaultAddress = defaultAddress;
        Unusable = unusable;
    }

    /// <summary>Gets a random value that changes with every change of the routes, so it only says whether two maps are the same.</summary>
    internal Guid Revision { get; }

    /// <summary>Gets the address of the cell for requests that name no tenant, or null without an active cell.</summary>
    internal string? DefaultAddress { get; }

    /// <summary>Gets the addresses of cells that the router cannot call. Their tenants count as tenants without a cell.</summary>
    internal IReadOnlyCollection<string> Unusable { get; }

    /// <summary>Builds the map from the rows of one snapshot, which can come in any order. Returns null without a revision.</summary>
    internal static RouteMap? From(IReadOnlyCollection<RouteRow> rows)
    {
        if (rows.FirstOrDefault(static row => row.Kind == "revision") is not { } revision)
            return null;
        var known = rows.Where(static row => row.Kind == "cell").ToLookup(static row => IsUsable(row.Name));
        var cells = known[true].ToDictionary(static row => row.Id!.Value, static row => row.Name.TrimEnd('/'));
        var map = new RouteMap(
            revision.Id!.Value,
            known[true].Where(static row => row.Flag).MinBy(static row => row.Place)?.Name.TrimEnd('/'),
            [.. known[false].Select(static row => row.Name)]);
        foreach (var row in rows.Where(static row => row.Kind == "tenant"))
        {
            var tenant = new RoutedTenant(row.Id!.Value, row.CellId is { } cell ? cells.GetValueOrDefault(cell) : null, row.Flag);
            map.tenants.Add(tenant.Id, tenant);
            map.codes.Add(row.Name, tenant);
        }

        map.AddNames(rows);
        return map;
    }

    internal RoutedTenant? FindById(Guid id) => tenants.GetValueOrDefault(id);

    internal RoutedTenant? FindByCode(string code) => codes.GetValueOrDefault(code);

    internal RoutedTenant? FindByHostname(string hostname) => hostnames.GetValueOrDefault(hostname);

    internal RoutedTenant? FindByKey(string key) => keys.GetValueOrDefault(key);

    /// <summary>The path of a request follows the address, so it cannot have a query.</summary>
    private static bool IsUsable(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        && !address.AsSpan().ContainsAny('?', '#');

    private void AddNames(IReadOnlyCollection<RouteRow> rows)
    {
        foreach (var row in rows)
        {
            if (row.Kind == "hostname")
                hostnames.Add(row.Name, tenants[row.Id!.Value]);
            else if (row.Kind == "key")
                keys.Add(row.Name, tenants[row.Id!.Value]);
        }
    }
}
