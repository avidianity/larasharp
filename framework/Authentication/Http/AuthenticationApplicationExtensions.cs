using Larasharp.Framework.Foundation;

namespace Larasharp.Framework.Authentication.Http;

/// <summary>Application builder extensions for registering Larasharp authentication middleware.</summary>
public static class AuthenticationApplicationExtensions
{
    /// <summary>Adds <see cref="AuthenticationMiddleware"/> to the HTTP pipeline using the optional default guard.</summary>
    public static IApplicationBuilder UseLarasharpAuthentication(this IApplicationBuilder app, string? guard = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.NeedsIsolationScope(nameof(UseLarasharpAuthentication));
        return string.IsNullOrWhiteSpace(guard)
            ? app.UseMiddleware<AuthenticationMiddleware>()
            : app.UseMiddleware<AuthenticationMiddleware>(guard);
    }
}
