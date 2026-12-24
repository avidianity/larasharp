using Larasharp.Framework.Configuration;
using Larasharp.Framework.Http.Contracts;

namespace Larasharp.Framework.Http.Cookies;

/// <summary>Default request-scoped implementation of <see cref="ICookieJar"/>.</summary>
public sealed class CookieJar : ICookieJar
{
    public static readonly TimeSpan ForeverDuration = TimeSpan.FromDays(400);

    private readonly CookieDefaultsOptions defaults;
    private readonly TimeProvider timeProvider;
    private readonly bool requireMiddleware;
    private readonly OrderedDictionary<string, OrderedDictionary<string, HttpCookie>> queued = new(StringComparer.Ordinal);
    private Action<HttpCookie>? onQueue;

    public CookieJar(CookieDefaultsOptions? defaults = null, TimeProvider? timeProvider = null)
        : this(defaults, timeProvider, requireMiddleware: false)
    {
    }

    internal CookieJar(CookieDefaultsOptions? defaults, TimeProvider? timeProvider, bool requireMiddleware)
    {
        this.defaults = defaults ?? new CookieDefaultsOptions();
        this.timeProvider = timeProvider ?? TimeProvider.System;
        this.requireMiddleware = requireMiddleware;
    }

    internal void Attach(Action<HttpCookie> queueValidator) => onQueue = queueValidator;

    public HttpCookie Make(
        string name,
        string value,
        TimeSpan? lifetime = null,
        string? path = null,
        string? domain = null,
        bool? secure = null,
        bool? httpOnly = null,
        SameSiteMode? sameSite = null)
    {
        var (resolvedPath, resolvedDomain, resolvedSecure) = ResolveAttributes(name, path, domain, secure);
        var resolvedHttpOnly = httpOnly ?? defaults.HttpOnly;
        var resolvedSameSite = sameSite ?? ParseSameSite(defaults.SameSite);
        var (expires, maxAge) = ResolveExpiration(lifetime);

        return new HttpCookie(
            name,
            value,
            expires,
            maxAge,
            resolvedPath,
            resolvedDomain,
            resolvedSecure,
            resolvedHttpOnly,
            resolvedSameSite);
    }

    public HttpCookie Forever(
        string name,
        string value,
        string? path = null,
        string? domain = null,
        bool? secure = null,
        bool? httpOnly = null,
        SameSiteMode? sameSite = null) =>
        Make(name, value, ForeverDuration, path, domain, secure, httpOnly, sameSite);

    public HttpCookie Forget(string name, string? path = null, string? domain = null)
    {
        var (resolvedPath, resolvedDomain, resolvedSecure) = ResolveAttributes(name, path, domain, secure: null);
        return new HttpCookie(
            name,
            string.Empty,
            expires: DateTimeOffset.UnixEpoch,
            maxAge: TimeSpan.Zero,
            path: resolvedPath,
            domain: resolvedDomain,
            secure: resolvedSecure,
            httpOnly: defaults.HttpOnly,
            sameSite: ParseSameSite(defaults.SameSite),
            isDeletion: true);
    }

    public void Queue(HttpCookie cookie)
    {
        ArgumentNullException.ThrowIfNull(cookie);
        if (onQueue is not null)
            onQueue(cookie);
        else if (requireMiddleware)
            throw new InvalidOperationException("Cannot queue cookies on an unattached ICookieJar. Register pipeline.UseCookies() in bootstrap/Application.cs and resolve ICookieJar from the active HTTP request scope.");

        if (!queued.TryGetValue(cookie.Name, out var byPath))
        {
            byPath = new OrderedDictionary<string, HttpCookie>(StringComparer.Ordinal);
            queued[cookie.Name] = byPath;
        }

        byPath[cookie.Path] = cookie;
    }

    public void Queue(
        string name,
        string value,
        TimeSpan? lifetime = null,
        string? path = null,
        string? domain = null,
        bool? secure = null,
        bool? httpOnly = null,
        SameSiteMode? sameSite = null) =>
        Queue(Make(name, value, lifetime, path, domain, secure, httpOnly, sameSite));

    public void Expire(string name, string? path = null, string? domain = null) =>
        Queue(Forget(name, path, domain));

    public void Unqueue(string name, string? path = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (!queued.TryGetValue(name, out var byPath))
            return;

        if (path is null)
        {
            queued.Remove(name);
            return;
        }

        byPath.Remove(path);
        if (byPath.Count == 0)
            queued.Remove(name);
    }

    public bool HasQueued(string name, string? path = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (!queued.TryGetValue(name, out var byPath))
            return false;

        return path is null ? byPath.Count > 0 : byPath.ContainsKey(path);
    }

    public HttpCookie? Queued(string name, string? path = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (!queued.TryGetValue(name, out var byPath) || byPath.Count == 0)
            return null;

        if (path is not null)
            return byPath.TryGetValue(path, out var exact) ? exact : null;

        return byPath.GetAt(byPath.Count - 1).Value;
    }

    public IReadOnlyList<HttpCookie> GetQueuedCookies()
    {
        var result = new List<HttpCookie>();
        foreach (var byPath in queued.Values)
        {
            foreach (var cookie in byPath.Values)
                result.Add(cookie);
        }

        return result;
    }

    private (string Path, string? Domain, bool Secure) ResolveAttributes(
        string? name,
        string? path,
        string? domain,
        bool? secure)
    {
        var isHostPrefix = name is not null && name.StartsWith("__Host-", StringComparison.OrdinalIgnoreCase);
        var isSecurePrefix = name is not null && name.StartsWith("__Secure-", StringComparison.OrdinalIgnoreCase);
        var resolvedPath = path ?? (isHostPrefix ? "/" : defaults.Path);
        var resolvedDomain = domain ?? (isHostPrefix ? null : defaults.Domain);
        var resolvedSecure = secure ?? (isHostPrefix || isSecurePrefix || defaults.Secure);
        return (resolvedPath, resolvedDomain, resolvedSecure);
    }

    private (DateTimeOffset? Expires, TimeSpan? MaxAge) ResolveExpiration(TimeSpan? lifetime)
    {
        if (lifetime is null || lifetime.Value == TimeSpan.Zero)
            return (null, null);

        if (lifetime.Value < TimeSpan.Zero)
            return (DateTimeOffset.UnixEpoch, TimeSpan.Zero);

        return (timeProvider.GetUtcNow().Add(lifetime.Value), lifetime.Value);
    }

    internal static SameSiteMode ParseSameSite(string sameSite) => sameSite.ToUpperInvariant() switch
    {
        "LAX" => SameSiteMode.Lax,
        "STRICT" => SameSiteMode.Strict,
        "NONE" => SameSiteMode.None,
        "UNSPECIFIED" => SameSiteMode.Unspecified,
        _ => throw new ArgumentException($"Unsupported SameSite value '{sameSite}'.", nameof(sameSite)),
    };
}
