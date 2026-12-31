using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Resolvers;

namespace Larasharp.Framework.Tenancy.Router;

/// <summary>
/// Finds the cell of a request in the same places as the resolvers of the application, and trusts none of them.
/// A value that names no known tenant goes to the default cell, which checks the request again and refuses it as it always does.
/// </summary>
internal sealed class RouteChoice(RouterSettings settings)
{
    private readonly TenancyOptions options = settings.Tenancy;

    internal Route Find(HttpRequest request, RouteMap map)
    {
        var host = request.Host.Value;
        if (!IsValid(request.Host))
            return new Route(null, StatusCodes.Status400BadRequest);
        if (options.IsCentralHost(host))
            return To(map.DefaultAddress);

        var isShared = options.IsSharedHost(host);
        if (isShared && HasRepeatedSource(request.Headers))
            return new Route(null, StatusCodes.Status400BadRequest);
        Guid[] tenants = [.. (isShared ? OnSharedHost(request, map) : OnOtherHost(request, map)).OfType<Guid>().Distinct()];
        return tenants switch
        {
            [var id] => To(map.FindById(id)?.Address ?? map.DefaultAddress),
            [] when isShared => To(map.DefaultAddress),
            [] => new Route(null, StatusCodes.Status404NotFound),
            _ => new Route(null, StatusCodes.Status400BadRequest),
        };
    }

    /// <summary>A request without a host is only unknown. Another one needs a host that can also stand in an address, for example with a possible port.</summary>
    private static bool IsValid(HostString host) =>
        !host.HasValue
        || (Uri.TryCreate($"http://u@{host.Value}/", UriKind.Absolute, out var uri)
            && uri.AbsolutePath == "/"
            && uri.Query.Length == 0
            && uri.Fragment.Length == 0);

    /// <summary>A cell gets a repeated header as one joined text, and can read another tenant in it than the router.</summary>
    private bool HasRepeatedSource(IHeaderDictionary headers) =>
        headers.Origin.Count > 1 || headers.Authorization.Count > 1 || (options.Header is { } name && headers[name].Count > 1);

    private static Route To(string? address) => new(address, StatusCodes.Status503ServiceUnavailable);

    /// <summary>Returns the tenants that the sources name. An id can be unknown, so the answer does not tell whether a tenant exists.</summary>
    private IEnumerable<Guid?> OnSharedHost(HttpRequest request, RouteMap map)
    {
        yield return FindByToken(request);
        yield return TenantSources.FindOriginHostname(request.Headers) is { } origin
            && !options.IsReservedHost(origin)
            && map.FindByHostname(origin) is { IsClosed: false } page ? page.Id : null;
        yield return FindByHeader(request, map, isServed: true);
        yield return FindByLink(request);
        yield return TenantKey.Read(request.Path) is [var key] ? map.FindByKey(key)?.Id : null;
    }

    private IEnumerable<Guid?> OnOtherHost(HttpRequest request, RouteMap map)
    {
        var owner = TenantHostname.TryNormalize(request.Host.Value) is { } hostname ? map.FindByHostname(hostname) : null;
        yield return owner?.Id;
        yield return FindByHeader(request, map, owner is not null);
    }

    private static Guid? FindByToken(HttpRequest request) =>
        TenantSources.FindBearerToken(request.Headers) is { } token ? TokenTenant.Read(token) : null;

    /// <summary>With shared hosts, the header counts only on a host that is shared or that a tenant owns.</summary>
    private Guid? FindByHeader(HttpRequest request, RouteMap map, bool isServed) =>
        (isServed || options.SharedHosts.Count == 0)
        && TenantSources.TryReadCode(request.Headers, options.Header, out var code)
        && code is not null ? map.FindByCode(code)?.Id : null;

    private Guid? FindByLink(HttpRequest request) =>
        !TenantSources.IsPreflight(request)
        && FileLink.Read(request, settings.FileOrigin!) is { } link
        && Guid.TryParse(link.Scope, out var id) ? id : null;
}
