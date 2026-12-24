using Larasharp.Framework.Configuration;
using Larasharp.Framework.Encryption;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Http.Cookies;
using Larasharp.Tests.Support.Http;
using Xunit;

namespace Larasharp.Tests.Unit.Http;

public sealed class CookieJarTests
{
    [Fact]
    public void MakeAppliesDefaultsAndLifetimeSemantics()
    {
        var clock = new ManualTime();
        var defaults = new CookieDefaultsOptions
        {
            Path = "/app",
            Domain = ".example.test",
            Secure = true,
            HttpOnly = true,
            SameSite = "strict",
        };
        var jar = new CookieJar(defaults, clock);

        var session = jar.Make("sid", "abc");
        Assert.Equal("sid", session.Name);
        Assert.Equal("abc", session.Value);
        Assert.Null(session.Expires);
        Assert.Null(session.MaxAge);
        Assert.Equal("/app", session.Path);
        Assert.Equal(".example.test", session.Domain);
        Assert.True(session.Secure);
        Assert.True(session.HttpOnly);
        Assert.Equal(SameSiteMode.Strict, session.SameSite);
        Assert.False(session.IsDeletion);

        var zero = jar.Make("zero", "v", TimeSpan.Zero);
        Assert.Null(zero.Expires);
        Assert.Null(zero.MaxAge);

        var timed = jar.Make("prefs", "dark", TimeSpan.FromMinutes(30), path: "/", domain: "sub.example.test",
            secure: true, httpOnly: false, sameSite: SameSiteMode.None);
        Assert.Equal(clock.GetUtcNow().AddMinutes(30), timed.Expires);
        Assert.Equal(TimeSpan.FromMinutes(30), timed.MaxAge);
        Assert.Equal("/", timed.Path);
        Assert.Equal("sub.example.test", timed.Domain);
        Assert.False(timed.HttpOnly);
        Assert.Equal(SameSiteMode.None, timed.SameSite);

        var negative = jar.Make("past", "old", TimeSpan.FromMinutes(-5));
        Assert.Equal(DateTimeOffset.UnixEpoch, negative.Expires);
        Assert.Equal(TimeSpan.Zero, negative.MaxAge);
    }

    [Fact]
    public void ForeverUses400DaysAndForgetCreatesDeletionCookie()
    {
        var clock = new ManualTime();
        var jar = new CookieJar(new CookieDefaultsOptions { Secure = false }, clock);

        var forever = jar.Forever("remember", "token-1");
        Assert.Equal(TimeSpan.FromDays(400), CookieJar.ForeverDuration);
        Assert.Equal(clock.GetUtcNow().AddDays(400), forever.Expires);
        Assert.Equal(TimeSpan.FromDays(400), forever.MaxAge);

        var forgotten = jar.Forget("remember", path: "/admin", domain: "example.test");
        Assert.Equal("remember", forgotten.Name);
        Assert.Equal(string.Empty, forgotten.Value);
        Assert.Equal(DateTimeOffset.UnixEpoch, forgotten.Expires);
        Assert.Equal(TimeSpan.Zero, forgotten.MaxAge);
        Assert.Equal("/admin", forgotten.Path);
        Assert.Equal("example.test", forgotten.Domain);
        Assert.True(forgotten.IsDeletion);
    }

    [Fact]
    public void QueueExpireUnqueueHasQueuedAndQueuedOperatePerNameAndPath()
    {
        var jar = new CookieJar(new CookieDefaultsOptions { Secure = false });

        Assert.False(jar.HasQueued("theme"));
        Assert.Null(jar.Queued("theme"));
        jar.Unqueue("missing");

        jar.Queue("theme", "light", path: "/");
        jar.Queue(jar.Make("theme", "dark", path: "/admin"));
        Assert.True(jar.HasQueued("theme"));
        Assert.True(jar.HasQueued("theme", "/"));
        Assert.True(jar.HasQueued("theme", "/admin"));
        Assert.False(jar.HasQueued("theme", "/other"));
        Assert.Equal("dark", jar.Queued("theme")?.Value);
        Assert.Equal("light", jar.Queued("theme", "/")?.Value);
        Assert.Null(jar.Queued("theme", "/other"));
        Assert.Equal(2, jar.GetQueuedCookies().Count);

        jar.Queue("theme", "system", path: "/");
        Assert.Equal("system", jar.Queued("theme", "/")?.Value);

        jar.Unqueue("theme", "/");
        Assert.False(jar.HasQueued("theme", "/"));
        Assert.True(jar.HasQueued("theme", "/admin"));

        jar.Unqueue("theme", "/admin");
        Assert.False(jar.HasQueued("theme"));
        Assert.Empty(jar.GetQueuedCookies());

        jar.Queue("a", "1", path: "/p1");
        jar.Queue("a", "2", path: "/p2");
        jar.Unqueue("a");
        Assert.False(jar.HasQueued("a"));

        jar.Expire("session", path: "/");
        var expired = jar.Queued("session", "/");
        Assert.NotNull(expired);
        Assert.True(expired.IsDeletion);
    }

    [Fact]
    public void HttpCookieValidatesNamesValuesAttributesSameSiteAndSize()
    {
        Assert.Throws<ArgumentException>(() => new HttpCookie("", "v"));
        Assert.Throws<ArgumentException>(() => new HttpCookie("bad name", "v"));
        Assert.Throws<ArgumentException>(() => new HttpCookie("bad=name", "v"));
        Assert.Throws<ArgumentException>(() => new HttpCookie("bad;name", "v"));
        Assert.Throws<ArgumentException>(() => new HttpCookie("bad\rname", "v"));
        Assert.Throws<ArgumentNullException>(() => new HttpCookie("ok", null!));
        Assert.Throws<ArgumentException>(() => new HttpCookie("ok", "line1\r\nline2"));
        Assert.Throws<ArgumentException>(() => new HttpCookie("ok", "null\0byte"));
        Assert.Throws<ArgumentException>(() => new HttpCookie("ok", "v", path: "no-slash"));
        Assert.Throws<ArgumentException>(() => new HttpCookie("ok", "v", path: "/bad;path"));
        Assert.Throws<ArgumentException>(() => new HttpCookie("ok", "v", domain: ""));
        Assert.Throws<ArgumentException>(() => new HttpCookie("ok", "v", domain: "bad domain"));
        Assert.Throws<ArgumentException>(() => new HttpCookie("ok", "v", secure: false, sameSite: SameSiteMode.None));

        var cookie = new HttpCookie("ok", "v1", secure: true, sameSite: SameSiteMode.None);
        var updated = cookie.WithValue("v2");
        Assert.Equal("v2", updated.Value);
        Assert.Equal(SameSiteMode.None, updated.SameSite);
        Assert.True(updated.Secure);

        Assert.Equal(SameSiteMode.Unspecified, CookieJar.ParseSameSite("unspecified"));
        Assert.Throws<ArgumentException>(() => CookieJar.ParseSameSite("invalid"));
    }

    [Fact]
    public void HttpCookieEnforcesAsciiAttributesRfc6265BisSizeLimitsAndCookiePrefixes()
    {
        // Non-ASCII paths and domains are rejected at creation time.
        Assert.Throws<ArgumentException>(() => new HttpCookie("ok", "v", path: "/é"));
        Assert.Throws<ArgumentException>(() => new HttpCookie("ok", "v", domain: "exámple.test"));

        // RFC 6265bis: 1024-byte limit per attribute value.
        var maxPath = "/" + new string('p', 1023);
        Assert.Equal(1024, new HttpCookie("ok", "v", path: maxPath).Path.Length);
        Assert.Throws<ArgumentException>(() => new HttpCookie("ok", "v", path: "/" + new string('p', 1024)));

        var maxDomain = new string('d', 1024);
        Assert.Equal(1024, new HttpCookie("ok", "v", domain: maxDomain).Domain!.Length);
        Assert.Throws<ArgumentException>(() => new HttpCookie("ok", "v", domain: new string('d', 1025)));

        // HttpCookie creation does not reject payloads whose URL-encoded plaintext exceeds 4096 bytes
        // because they may fit when encrypted; plaintext size is enforced at queue/append time.
        var cjkCookie = new HttpCookie("cjk", new string('漢', 460), path: "/some/long/path", domain: "example.test", secure: true, httpOnly: true);
        Assert.Equal(460, cjkCookie.Value.Length);

        // __Secure- prefix requires Secure=true.
        Assert.Throws<ArgumentException>(() => new HttpCookie("__Secure-sid", "v", secure: false));
        Assert.Throws<ArgumentException>(() => new HttpCookie("__secure-sid", "v", secure: false));
        Assert.True(new HttpCookie("__Secure-sid", "v", secure: true).Secure);

        // __Host- prefix requires Secure=true, Path="/", and no Domain.
        Assert.Throws<ArgumentException>(() => new HttpCookie("__Host-sid", "v", secure: false, path: "/", domain: null));
        Assert.Throws<ArgumentException>(() => new HttpCookie("__Host-sid", "v", secure: true, path: "/app", domain: null));
        Assert.Throws<ArgumentException>(() => new HttpCookie("__Host-sid", "v", secure: true, path: "/", domain: "example.test"));
        Assert.Throws<ArgumentException>(() => new HttpCookie("__host-sid", "v", secure: false, path: "/", domain: null));
        var validHost = new HttpCookie("__Host-sid", "v", secure: true, path: "/", domain: null);
        Assert.Equal("/", validHost.Path);
        Assert.Null(validHost.Domain);
    }

    [Fact]
    public void PrefixDefaultsForceRequiredAttributesWhileRejectingExplicitConflicts()
    {
        var defaults = new CookieDefaultsOptions
        {
            Path = "/app",
            Domain = ".example.test",
            Secure = false,
        };
        var jar = new CookieJar(defaults, new ManualTime());

        var host = jar.Make("__Host-sid", "v");
        Assert.True(host.Secure);
        Assert.Equal("/", host.Path);
        Assert.Null(host.Domain);

        var hostLower = jar.Make("__host-sid", "v");
        Assert.True(hostLower.Secure);
        Assert.Equal("/", hostLower.Path);
        Assert.Null(hostLower.Domain);

        var hostForever = jar.Forever("__Host-sid", "v");
        Assert.True(hostForever.Secure);
        Assert.Equal("/", hostForever.Path);
        Assert.Null(hostForever.Domain);

        var hostForgot = jar.Forget("__Host-sid");
        Assert.True(hostForgot.Secure);
        Assert.Equal("/", hostForgot.Path);
        Assert.Null(hostForgot.Domain);
        Assert.True(hostForgot.IsDeletion);

        var secure = jar.Make("__Secure-sid", "v");
        Assert.True(secure.Secure);
        Assert.Equal("/app", secure.Path);
        Assert.Equal(".example.test", secure.Domain);

        var secureLower = jar.Make("__secure-sid", "v");
        Assert.True(secureLower.Secure);

        var secureForgot = jar.Forget("__Secure-sid");
        Assert.True(secureForgot.Secure);
        Assert.Equal("/app", secureForgot.Path);
        Assert.Equal(".example.test", secureForgot.Domain);
        Assert.True(secureForgot.IsDeletion);

        Assert.Throws<ArgumentException>(() => jar.Make("__Host-sid", "v", secure: false));
        Assert.Throws<ArgumentException>(() => jar.Make("__Host-sid", "v", path: "/app"));
        Assert.Throws<ArgumentException>(() => jar.Make("__Host-sid", "v", domain: "example.test"));
        Assert.Throws<ArgumentException>(() => jar.Forget("__Host-sid", path: "/app"));
        Assert.Throws<ArgumentException>(() => jar.Forget("__Host-sid", domain: "example.test"));
        Assert.Throws<ArgumentException>(() => jar.Make("__Secure-sid", "v", secure: false));
    }

    [Fact]
    public void CookieValuePrefixBindsToNameAndSupportsKeyRotation()
    {
        var key1 = Encrypter.GenerateKey();
        var key2 = Encrypter.GenerateKey();
        var prefix = CookieValuePrefix.Create("session", key1);

        Assert.True(CookieValuePrefix.TryStrip("session", prefix + "payload", [key2, key1], out var value));
        Assert.Equal("payload", value);
        Assert.True(CookieValuePrefix.TryStrip("session", prefix, [key1], out var empty));
        Assert.Equal(string.Empty, empty);

        Assert.False(CookieValuePrefix.TryStrip("other", prefix + "payload", [key1], out _));
        Assert.False(CookieValuePrefix.TryStrip("session", prefix + "payload", [key2], out _));
        Assert.False(CookieValuePrefix.TryStrip("session", "too-short", [key1], out _));
        Assert.False(CookieValuePrefix.TryStrip("session", new string('a', 70), [key1], out _));
    }
}
