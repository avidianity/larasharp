using Larasharp.Framework.Http.ContentNegotiation;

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
