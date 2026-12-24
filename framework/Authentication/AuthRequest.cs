using System.Collections.Frozen;

namespace Larasharp.Framework.Authentication;

/// <summary>Transport-agnostic snapshot of an incoming request used by authentication guards.</summary>
public sealed class AuthRequest
{
    private static readonly FrozenDictionary<string, string> EmptyIgnoreCase =
        FrozenDictionary<string, string>.Empty.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, string> EmptyOrdinal =
        FrozenDictionary<string, string>.Empty.ToFrozenDictionary(StringComparer.Ordinal);

    public AuthRequest(
        IReadOnlyDictionary<string, string>? headers = null,
        IReadOnlyDictionary<string, string>? cookies = null,
        IReadOnlyDictionary<string, string>? query = null,
        string path = "/",
        string method = "GET",
        string scheme = "https",
        string pathBase = "")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        ArgumentException.ThrowIfNullOrWhiteSpace(scheme);
        ArgumentNullException.ThrowIfNull(pathBase);

        Headers = headers is null
            ? EmptyIgnoreCase
            : headers.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
        Cookies = cookies is null
            ? EmptyOrdinal
            : cookies.ToFrozenDictionary(StringComparer.Ordinal);
        Query = query is null
            ? EmptyIgnoreCase
            : query.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
        Path = path;
        PathBase = pathBase.TrimEnd('/');
        Method = method;
        Scheme = scheme;
    }

    public IReadOnlyDictionary<string, string> Headers { get; }

    public IReadOnlyDictionary<string, string> Cookies { get; }

    public IReadOnlyDictionary<string, string> Query { get; }

    public string Path { get; }

    /// <summary>Gets the public path in front of <see cref="Path"/> that a proxy or the host removed, without a trailing slash.</summary>
    public string PathBase { get; }

    public string Method { get; }

    public string Scheme { get; }

    /// <summary>Returns the bearer token from the <c>Authorization</c> header, or null if absent or malformed.</summary>
    public string? GetBearerToken()
    {
        if (!Headers.TryGetValue("Authorization", out var header) || string.IsNullOrWhiteSpace(header))
            return null;

        const string prefix = "Bearer ";
        if (!header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return null;

        var token = header[prefix.Length..].Trim();
        return token.Length > 0 ? token : null;
    }

    /// <summary>Gets a header value by name (case-insensitive), or null if not present.</summary>
    public string? GetHeader(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return Headers.TryGetValue(name, out var value) ? value : null;
    }

    /// <summary>Gets a cookie value by name, or null if not present.</summary>
    public string? GetCookie(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return Cookies.TryGetValue(name, out var value) ? value : null;
    }

    /// <summary>Creates an <see cref="AuthRequest"/> snapshot from an ASP.NET Core <see cref="HttpContext"/>.</summary>
    public static AuthRequest FromHttpContext(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var request = context.Request;

        var headers = new Dictionary<string, string>(request.Headers.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, values) in request.Headers)
        {
            var value = values.ToString();
            if (!string.IsNullOrEmpty(value))
                headers[key] = value;
        }

        var cookies = new Dictionary<string, string>(request.Cookies.Count, StringComparer.Ordinal);
        foreach (var (key, value) in request.Cookies)
            cookies[key] = value;

        var query = new Dictionary<string, string>(request.Query.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, values) in request.Query)
            query[key] = values.ToString();

        var path = request.Path.HasValue ? request.Path.Value! : "/";
        var method = string.IsNullOrWhiteSpace(request.Method) ? "GET" : request.Method;
        var scheme = string.IsNullOrWhiteSpace(request.Scheme) ? "http" : request.Scheme;

        return new AuthRequest(headers, cookies, query, path, method, scheme, request.PathBase.Value ?? string.Empty);
    }
}
