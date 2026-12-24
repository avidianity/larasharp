using Larasharp.Framework.Encryption;
using Larasharp.Framework.Encryption.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Http.Cookies;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;

namespace Larasharp.Framework.Http.Middleware;

/// <summary>Decrypts incoming cookies and encrypts outgoing queued and direct response cookies.</summary>
internal sealed class CookieMiddleware
{
    private const int MinEnvelopeBase64Length = 52;
    private static readonly CookieEncryptionOptions DefaultOptions = new();

    private readonly RequestDelegate next;
    private readonly Action<CookieEncryptionOptions>? configure;

    public CookieMiddleware(RequestDelegate next, Action<CookieEncryptionOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(next);
        this.next = next;
        this.configure = configure;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Features.Get<CookieMiddlewareFeature>() is { } existingFeature)
        {
            var reenteredJar = context.RequestServices.GetService<ICookieJar>();
            var attachedNewJar = existingFeature.AttachJar(reenteredJar, context.RequestServices);
            try
            {
                await next(context).ConfigureAwait(false);
            }
            finally
            {
                if (attachedNewJar)
                    existingFeature.CaptureAndDetachJar(reenteredJar);
            }

            return;
        }

        var options = ResolveOptions(context.RequestServices, configure);
        var encrypter = options.Encrypt
            ? FixScope(context.RequestServices.GetService<IEncrypter>())
                ?? throw new InvalidOperationException("Cookie encryption is enabled, but no IEncrypter service is registered.")
            : null;

        var isolationScope = context.RequestServices.GetService<IIsolationScope>()?.Current;
        var feature = new CookieMiddlewareFeature(context, options, encrypter, isolationScope);
        context.Features.Set(feature);
        feature.AttachJar(context.RequestServices.GetService<ICookieJar>(), context.RequestServices);

        DecryptIncomingCookies(context, encrypter, options, isolationScope);
        WrapOutgoingCookies(context, encrypter, options, isolationScope);

        context.Response.OnStarting(() =>
        {
            feature.ResponseStarting = true;
            FlushQueuedCookies(context, feature);
            return Task.CompletedTask;
        });

        await next(context).ConfigureAwait(false);

        if ((feature.ResponseStarting || context.Response.HasStarted) && feature.HasQueuedCookies())
            throw new InvalidOperationException("Cannot queue cookies after the HTTP response has already started.");
    }

    /// <summary>Keeps the scope of the request, because code that sets a cookie can run in another scope.</summary>
    private static IEncrypter? FixScope(IEncrypter? encrypter) => encrypter is ScopedEncrypter scoped ? scoped.Current : encrypter;

    internal static CookieEncryptionOptions ResolveOptions(
        IServiceProvider services,
        Action<CookieEncryptionOptions>? configure)
    {
        var configured = services.GetService<IOptions<CookieEncryptionOptions>>()?.Value ?? DefaultOptions;
        if (configure is null)
        {
            configured.Validate();
            return configured;
        }

        var copy = configured.Clone();
        configure(copy);
        copy.Validate();
        return copy;
    }

    private static void DecryptIncomingCookies(
        HttpContext context, IEncrypter? encrypter, CookieEncryptionOptions options, string? isolationScope)
    {
        var incoming = context.Request.Cookies;
        var decrypted = new Dictionary<string, string>(incoming.Count, StringComparer.Ordinal);
        IReadOnlyList<ReadOnlyMemory<byte>>? keys = null;

        foreach (var (name, rawValue) in incoming)
        {
            if (options.IsExcepted(name))
            {
                decrypted[name] = rawValue;
                continue;
            }

            if (encrypter is null)
                continue;

            keys ??= encrypter.GetAllKeys();
            if (TryDecryptCookie(encrypter, keys, name, rawValue, isolationScope, out var plainValue))
                decrypted[name] = plainValue;
        }

        context.Features.Set<IRequestCookiesFeature>(new DecryptedRequestCookiesFeature(decrypted));
    }

    private static bool TryDecryptCookie(
        IEncrypter encrypter,
        IReadOnlyList<ReadOnlyMemory<byte>> keys,
        string name,
        string rawValue,
        string? isolationScope,
        out string plainValue)
    {
        plainValue = string.Empty;
        if (string.IsNullOrEmpty(rawValue))
            return false;

        if (encrypter is Encrypter && !LooksLikeEncryptedPayload(rawValue))
            return false;

        try
        {
            var decrypted = encrypter.DecryptString(rawValue);
            return CookieValuePrefix.TryStrip(name, decrypted, keys, out plainValue, isolationScope);
        }
        catch (DecryptException)
        {
            return false;
        }
    }

    private static bool LooksLikeEncryptedPayload(string rawValue)
    {
        if (rawValue.Length < MinEnvelopeBase64Length || rawValue.Length % 4 != 0)
            return false;

        var buffer = new byte[(rawValue.Length / 4) * 3];
        if (!Convert.TryFromBase64String(rawValue, buffer, out var bytesWritten) || bytesWritten < 2)
            return false;

        var span = buffer.AsSpan(0, bytesWritten);
        return span[0] == (byte)'{' && span[^1] == (byte)'}' && span.IndexOf("\"iv\""u8) >= 0;
    }

    private static void WrapOutgoingCookies(
        HttpContext context, IEncrypter? encrypter, CookieEncryptionOptions options, string? isolationScope)
    {
        var existing = context.Features.Get<IResponseCookiesFeature>() ?? new ResponseCookiesFeature(context.Features);
        var wrapped = new EncryptingResponseCookiesFeature(existing.Cookies, encrypter, options, isolationScope);
        context.Features.Set<IResponseCookiesFeature>(wrapped);
    }

    private static void FlushQueuedCookies(HttpContext context, CookieMiddlewareFeature feature)
    {
        feature.AttachJar(context.RequestServices.GetService<ICookieJar>(), context.RequestServices);
        var encryptingFeature = context.Features.Get<IResponseCookiesFeature>() as EncryptingResponseCookiesFeature;

        foreach (var cookie in feature.DrainQueuedCookies())
        {
            if (encryptingFeature is not null && feature.TryTakePreEncrypted(cookie, out var encrypted))
            {
                encryptingFeature.AppendPreEncrypted(cookie.Name, encrypted, cookie.ToCookieOptions());
                continue;
            }

            HttpContextExtensions.WriteCookie(context.Response.Cookies, cookie);
        }
    }
}
