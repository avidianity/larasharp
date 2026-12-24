using Larasharp.Framework.Http.ContentNegotiation;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Http.Cookies;

namespace Larasharp.Framework.Http;

/// <summary>Request helpers for reading common HTTP context metadata.</summary>
public static class HttpContextExtensions
{
    /// <summary>Returns the current request identifier.</summary>
    public static string RequestId(this HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.TraceIdentifier;
    }

    /// <summary>Returns the caller's remote IP address, normalizing IPv4-mapped IPv6 addresses to IPv4.</summary>
    public static string? ClientIp(this HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return HttpOptions.NormalizeIp(context.Connection.RemoteIpAddress)?.ToString();
    }

    /// <summary>Extracts the trimmed bearer token from the <c>Authorization</c> header, or null when absent or empty.</summary>
    public static string? BearerToken(this HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        foreach (var header in context.Request.Headers.Authorization)
        {
            if (TryExtractBearer(header) is { } token)
            {
                return token;
            }
        }

        return null;
    }

    /// <summary>Returns true when the request expects a JSON response based on <c>Accept</c> or <c>X-Requested-With</c>.</summary>
    public static bool ExpectsJson(this HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        foreach (var media in MediaTypes.ParseAccept(context.Request.Headers.Accept))
        {
            if ((media.Quality ?? 1.0) > 0
                && (media.MediaType.Equals(MediaTypes.Json, StringComparison.OrdinalIgnoreCase)
                    || media.MediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return context.Request.Headers["X-Requested-With"].Any(
            static value => string.Equals(value?.Trim(), "XMLHttpRequest", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Returns the request cookie value for <paramref name="name"/>, or null when absent.</summary>
    public static string? Cookie(this HttpContext context, string name)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrEmpty(name);
        return context.Request.Cookies.TryGetValue(name, out var value) ? value : null;
    }

    /// <summary>Returns true when the request contains a cookie with the given <paramref name="name"/>.</summary>
    public static bool HasCookie(this HttpContext context, string name)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrEmpty(name);
        return context.Request.Cookies.ContainsKey(name);
    }

    /// <summary>Returns the request-scoped <see cref="ICookieJar"/>.</summary>
    public static ICookieJar Cookies(this HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var jar = context.RequestServices.GetRequiredService<ICookieJar>();
        context.Features.Get<CookieMiddlewareFeature>()?.AttachJar(jar, context.RequestServices);
        return jar;
    }

    /// <summary>Queues an existing cookie to be sent when the response starts.</summary>
    public static void QueueCookie(this HttpContext context, HttpCookie cookie)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(cookie);
        var feature = EnsureCanQueue(context);
        var jar = context.Cookies();
        if (jar is not CookieJar)
            feature.ValidateQueuedCookie(cookie);
        jar.Queue(cookie);
    }

    /// <summary>Creates and queues a cookie to be sent when the response starts.</summary>
    public static void QueueCookie(
        this HttpContext context,
        string name,
        string value,
        TimeSpan? lifetime = null,
        string? path = null,
        string? domain = null,
        bool? secure = null,
        bool? httpOnly = null,
        SameSiteMode? sameSite = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        var feature = EnsureCanQueue(context);
        var jar = context.Cookies();
        var cookie = jar.Make(name, value, lifetime, path, domain, secure, httpOnly, sameSite);
        if (jar is not CookieJar)
            feature.ValidateQueuedCookie(cookie);
        jar.Queue(cookie);
    }

    /// <summary>Immediately writes <paramref name="cookie"/> to the outgoing HTTP response.</summary>
    public static void AppendCookie(this HttpContext context, HttpCookie cookie)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(cookie);
        if (!cookie.IsDeletion && context.Features.Get<CookieMiddlewareFeature>() is null)
            CookieValidator.ValidateSize(cookie.Name, cookie.Value, encrypted: false);
        WriteCookie(context.Response.Cookies, cookie);
    }

    /// <summary>Queues an expiring cookie to remove <paramref name="name"/> from the client.</summary>
    public static void ForgetCookie(this HttpContext context, string name, string? path = null, string? domain = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        EnsureCanQueue(context);
        var jar = context.Cookies();
        jar.Expire(name, path, domain);
    }

    internal static void WriteCookie(IResponseCookies responseCookies, HttpCookie cookie)
    {
        var options = cookie.ToCookieOptions();
        if (cookie.IsDeletion)
        {
            if (options.Expires is null || options.Expires > DateTimeOffset.UnixEpoch)
                options.Expires = DateTimeOffset.UnixEpoch;
            responseCookies.Append(cookie.Name, string.Empty, options);
            return;
        }

        responseCookies.Append(cookie.Name, cookie.Value, options);
    }

    private static CookieMiddlewareFeature EnsureCanQueue(HttpContext context)
    {
        var feature = context.Features.Get<CookieMiddlewareFeature>()
            ?? throw new InvalidOperationException("Cannot queue cookies because UseCookies() middleware is not active for this request. Register pipeline.UseCookies() in bootstrap/Application.cs.");
        feature.ValidateCanQueue();
        return feature;
    }

    private static string? TryExtractBearer(string? header)
    {
        const string Prefix = "Bearer ";
        var trimmed = header?.Trim();
        if (trimmed is null || !trimmed.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var token = trimmed[Prefix.Length..].Trim();
        return token.Length > 0 ? token : null;
    }
}
