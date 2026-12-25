using Microsoft.Extensions.Primitives;

namespace Larasharp.Framework.Tenancy.Middleware;

/// <summary>
/// Gives each tenant its own cookies on a shared host.
/// In the browser their names end with the ID of the tenant. The application sees only the cookies of its tenant, with their own names.
/// </summary>
internal static class TenantCookies
{
    /// <summary>Call it before the application adds its response callbacks, because the callback that is added first runs last.</summary>
    internal static void Separate(HttpContext context, Tenant tenant)
    {
        var suffix = "." + tenant.Id.ToString("N");
        context.Request.Headers.Cookie = Keep(context.Request.Headers.Cookie, suffix);
        context.Response.OnStarting(() =>
        {
            context.Response.Headers.SetCookie = Mark(context.Response.Headers.SetCookie, suffix);
            return Task.CompletedTask;
        });
    }

    private static StringValues Keep(StringValues header, string suffix)
    {
        List<string> kept = [];
        foreach (var cookie in header.SelectMany(static value => (value ?? string.Empty).Split(';', StringSplitOptions.TrimEntries)))
        {
            var end = cookie.IndexOf('=', StringComparison.Ordinal);
            if (end > suffix.Length && cookie[..end].EndsWith(suffix, StringComparison.Ordinal))
                kept.Add(cookie[..(end - suffix.Length)] + cookie[end..]);
        }

        return kept.Count == 0 ? StringValues.Empty : string.Join("; ", kept);
    }

    private static StringValues Mark(StringValues header, string suffix) =>
        header.Select(cookie => cookie?.IndexOf('=', StringComparison.Ordinal) is { } end and > 0 ? cookie.Insert(end, suffix) : cookie).ToArray();
}
