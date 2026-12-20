using System.Reflection;
using System.Security.Claims;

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
    /// Returns the key that identifies the caller for rate limits and idempotency keys.
    /// An authenticated user is identified by user ID, an anonymous caller by address.
    /// </summary>
    public Func<HttpContext, string> Caller { get; set; } = DefaultCaller;

    private static string DefaultCaller(HttpContext context)
    {
        var user = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        return user is null
            ? "anonymous:" + context.Connection.RemoteIpAddress
            : "user:" + user;
    }
}
