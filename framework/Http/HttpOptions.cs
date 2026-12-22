using Microsoft.Extensions.Primitives;
using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.Http;

/// <summary>Settings for the HTTP framework. The host maps configuration onto these values.</summary>
public sealed class HttpOptions
{
    public const string DefaultLimiter = "api";

    /// <summary>The build version reported in health, headers and published contracts.</summary>
    public string BuildVersion { get; set; } = (Assembly.GetEntryAssembly()?.GetName().Version ?? typeof(HttpOptions).Assembly.GetName().Version!).ToString(3);

    /// <summary>The response header that carries <see cref="BuildVersion"/>.</summary>
    public string VersionHeader { get; set; } = "Larasharp-Version";

    /// <summary>The largest request body an endpoint accepts unless it declares its own limit.</summary>
    public long MaxRequestBodyBytes { get; set; } = 64 * 1024;

    /// <summary>The largest JSON response body buffered for TOON content negotiation before streaming through untouched.</summary>
    public int MaxNegotiationBufferBytes { get; set; } = 4 * 1024 * 1024;

    /// <summary>Maximum number of idempotency entries retained in the in-memory store.</summary>
    public int MaxIdempotencyEntries { get; set; } = 10_000;

    /// <summary>Maximum combined response body bytes retained in the in-memory idempotency store.</summary>
    public long MaxIdempotencyBodyBytes { get; set; } = 64 * 1024 * 1024;

    /// <summary>How long an idempotency key keeps its first response.</summary>
    public TimeSpan IdempotencyLifetime { get; set; } = TimeSpan.FromHours(24);

    /// <summary>How long a duplicate request waits for the owner before returning 503.</summary>
    public TimeSpan IdempotencyWait { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>How long the host waits for in-flight requests during shutdown.</summary>
    public TimeSpan ShutdownTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How long identical server errors are reported once.</summary>
    public TimeSpan ErrorReportWindow { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Requests per minute for each named limiter.</summary>
    public IDictionary<string, int> RateLimits { get; } = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        [DefaultLimiter] = 300,
        ["sign-in"] = 10,
        ["uploads"] = 30,
    };

    /// <summary>
    /// Optional reverse-proxy forwarded headers configuration. When null, forwarded headers are ignored.
    /// </summary>
    public Action<ForwardedHeadersOptions>? ForwardedHeaders { get; set; }

    /// <summary>
    /// Returns the key that identifies the caller for rate limits and idempotency keys.
    /// An authenticated user is identified by user ID, an unauthenticated request with an
    /// <c>Authorization</c> header by its credential hash, and a plain anonymous caller by address.
    /// </summary>
    public Func<HttpContext, string> Caller { get; set; } = DefaultCaller;

    internal static IPAddress? NormalizeIp(IPAddress? address) =>
        address is { IsIPv4MappedToIPv6: true } ? address.MapToIPv4() : address;

    internal static string? AuthenticatedUserId(HttpContext context) =>
        context.User.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? context.User.FindFirstValue("sub");

    internal static string? HashHeader(StringValues values)
    {
        if (values.Count == 0)
            return null;

        var combined = string.Join('\n', values.ToArray());
        return string.IsNullOrWhiteSpace(combined)
            ? null
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(combined)));
    }

    private static string DefaultCaller(HttpContext context)
    {
        if (AuthenticatedUserId(context) is { } user)
            return "user:" + user;

        if (HashHeader(context.Request.Headers.Authorization) is { } authorizationHash)
            return "credential:" + authorizationHash;

        if (NormalizeIp(context.Connection.RemoteIpAddress) is { } ip)
            return "anonymous:" + ip;

        var scope = !string.IsNullOrWhiteSpace(context.TraceIdentifier)
            ? context.TraceIdentifier
            : Guid.NewGuid().ToString("N");
        return "anonymous:ephemeral:" + scope;
    }
}
