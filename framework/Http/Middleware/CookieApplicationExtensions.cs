using Larasharp.Framework.Encryption.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Http.Cookies;

namespace Larasharp.Framework.Http.Middleware;

/// <summary>Application builder extensions for registering Larasharp cookie encryption and queueing middleware.</summary>
public static class CookieApplicationExtensions
{
    private const string RegisteredKey = "Larasharp.Http.Cookies.UseCookiesRegistered";

    /// <summary>Adds <see cref="CookieMiddleware"/> to decrypt incoming cookies and write encrypted queued cookies.</summary>
    public static IApplicationBuilder UseCookies(
        this IApplicationBuilder app,
        Action<CookieEncryptionOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (app.Properties.ContainsKey(RegisteredKey) && configure is not null)
            throw new InvalidOperationException("UseCookies() has already been registered on this pipeline. Configure cookie options on the first UseCookies() call or via CookieEncryptionOptions.");

        var options = CookieMiddleware.ResolveOptions(app.ApplicationServices, configure);
        if (options.Encrypt && app.ApplicationServices.GetService<IEncrypter>() is null)
            throw new InvalidOperationException("Cookie encryption is enabled, but no IEncrypter service is registered.");

        app.NeedsIsolationScope(nameof(UseCookies));
        app.Properties[RegisteredKey] = true;
        return configure is null
            ? app.UseMiddleware<CookieMiddleware>()
            : app.UseMiddleware<CookieMiddleware>(configure);
    }
}
