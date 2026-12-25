using Microsoft.Net.Http.Headers;

namespace Larasharp.Framework.Tenancy.Resolvers;

/// <summary>
/// Reads the values of a request that can name a tenant on a shared host.
/// It needs only the headers, so a router in front of the application can read the same values. Nothing here is verified.
/// </summary>
internal static class TenantSources
{
    private const string Bearer = "Bearer ";

    /// <summary>Gets the bearer token, by the same rules as the guards.</summary>
    internal static string? FindBearerToken(IHeaderDictionary headers)
    {
        var value = headers.Authorization.ToString();
        if (!value.StartsWith(Bearer, StringComparison.OrdinalIgnoreCase))
            return null;
        var token = value[Bearer.Length..].Trim();
        return token.Length > 0 ? token : null;
    }

    /// <summary>Gets the normalized hostname of the page that sent the request, or null for an origin without one.</summary>
    internal static string? FindOriginHostname(IHeaderDictionary headers) =>
        headers.Origin is [{ } origin]
        && Uri.TryCreate(origin, UriKind.Absolute, out var page)
        && (page.Scheme == Uri.UriSchemeHttps || page.Scheme == Uri.UriSchemeHttp)
            ? TenantHostname.TryNormalize(page.IdnHost)
            : null;

    /// <summary>Reads the tenant code in the configured header. Returns false when the header has more than one value.</summary>
    internal static bool TryReadCode(IHeaderDictionary headers, string? name, out string? code)
    {
        code = null;
        if (name is null || !headers.TryGetValue(name, out var values))
            return true;
        code = values.ToString();
        return values.Count == 1 && !code.Contains(',', StringComparison.Ordinal);
    }

    /// <summary>Tells whether a browser asks for permission first. The browser sends no token and no custom header with such a request.</summary>
    internal static bool IsPreflight(HttpRequest request) =>
        HttpMethods.IsOptions(request.Method) && request.Headers.ContainsKey(HeaderNames.AccessControlRequestMethod);
}
