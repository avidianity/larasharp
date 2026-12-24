using Larasharp.Framework.Encryption;
using Larasharp.Framework.Encryption.Contracts;
using Larasharp.Framework.Http.Contracts;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Http.Cookies;

internal sealed class CookieMiddlewareFeature(
    HttpContext context,
    CookieEncryptionOptions options,
    IEncrypter? encrypter,
    string? isolationScope)
{
    private readonly List<ICookieJar> jars = [];
    private readonly OrderedDictionary<string, OrderedDictionary<string, HttpCookie>> captured = new(StringComparer.Ordinal);
    private Dictionary<HttpCookie, string>? preEncrypted;

    internal bool ResponseStarting { get; set; }

    internal bool AttachJar(ICookieJar? jar, IServiceProvider? services = null)
    {
        if (jar is null)
            return false;

        var added = false;
        if (!jars.Any(existing => ReferenceEquals(existing, jar)))
        {
            jars.Add(jar);
            added = true;
        }

        if (jar is CookieJar concreteJar)
            concreteJar.Attach(ValidateQueuedCookie);

        services?.GetService<CookieScopeCapture>()?.Track(this, jar);
        return added;
    }

    internal void CaptureAndDetachJar(ICookieJar? jar)
    {
        if (jar is null)
            return;

        var index = jars.FindIndex(existing => ReferenceEquals(existing, jar));
        if (index < 0)
            return;

        for (var i = 0; i <= index; i++)
            DrainJarIntoCaptured(jars[i]);

        jars.RemoveAt(index);
    }

    internal void ValidateCanQueue()
    {
        if (ResponseStarting || context.Response.HasStarted)
            throw new InvalidOperationException("Cannot queue cookies after the HTTP response has already started.");
    }

    internal void ValidateQueuedCookie(HttpCookie cookie)
    {
        ValidateCanQueue();
        if (cookie.IsDeletion)
            return;

        if (options.IsExcepted(cookie.Name) || encrypter is null)
        {
            CookieValidator.ValidateSize(cookie.Name, cookie.Value, encrypted: false);
            return;
        }

        if (encrypter is Encrypter)
        {
            CookieValidator.ValidateEncryptedPlaintextSize(cookie.Name, cookie.Value, encrypter.Cipher);
            return;
        }

        var prefixed = CookieValuePrefix.Create(cookie.Name, encrypter.Key.Span, isolationScope) + cookie.Value;
        var encrypted = encrypter.EncryptString(prefixed);
        CookieValidator.ValidateSize(cookie.Name, encrypted, encrypted: true);
        preEncrypted ??= new Dictionary<HttpCookie, string>(ReferenceEqualityComparer.Instance);
        preEncrypted[cookie] = encrypted;
    }

    internal bool TryTakePreEncrypted(HttpCookie cookie, [NotNullWhen(true)] out string? encrypted)
    {
        if (preEncrypted is not null && preEncrypted.Remove(cookie, out encrypted))
            return true;

        encrypted = null;
        return false;
    }

    internal bool HasQueuedCookies() =>
        captured.Count > 0 || jars.Any(static jar => jar.GetQueuedCookies().Count > 0);

    internal IReadOnlyList<HttpCookie> DrainQueuedCookies()
    {
        foreach (var jar in jars)
            DrainJarIntoCaptured(jar);

        var result = new List<HttpCookie>();
        foreach (var byPath in captured.Values)
        {
            foreach (var cookie in byPath.Values)
                result.Add(cookie);
        }

        captured.Clear();
        return result;
    }

    private void DrainJarIntoCaptured(ICookieJar jar)
    {
        foreach (var cookie in jar.GetQueuedCookies().ToArray())
        {
            jar.Unqueue(cookie.Name, cookie.Path);
            StoreCaptured(cookie);
        }
    }

    private void StoreCaptured(HttpCookie cookie)
    {
        if (!captured.TryGetValue(cookie.Name, out var byPath))
        {
            byPath = new OrderedDictionary<string, HttpCookie>(StringComparer.Ordinal);
            captured[cookie.Name] = byPath;
        }
        else if (byPath.TryGetValue(cookie.Path, out var previous) && !ReferenceEquals(previous, cookie))
        {
            preEncrypted?.Remove(previous);
        }

        byPath[cookie.Path] = cookie;
    }
}
