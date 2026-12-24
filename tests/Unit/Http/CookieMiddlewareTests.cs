using Larasharp.Framework.Configuration;
using Larasharp.Framework.Encryption;
using Larasharp.Framework.Encryption.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Http.Cookies;
using Larasharp.Framework.Http.Middleware;
using Larasharp.Tests.Support.Http;
using Microsoft.AspNetCore.Http.Features;
using System.Diagnostics.Metrics;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Unit.Http;

public sealed class CookieMiddlewareTests
{
    [Fact]
    public async Task DecryptsValidCookiesDropsInvalidOnesAndEncryptsOutgoingCookies()
    {
        var oldKey = Encrypter.GenerateKey();
        var newKey = Encrypter.GenerateKey();
        var oldEncrypter = new Encrypter(oldKey);
        var encrypter = new Encrypter(newKey, previousKeys: [oldKey]);
        var cbcKey = Encrypter.GenerateKey("AES-256-CBC");
        var cbcEncrypter = new Encrypter(cbcKey, "AES-256-CBC");
        var cbcValid = cbcEncrypter.EncryptString(CookieValuePrefix.Create("cbc_cookie", cbcKey) + "cbc-val");
        var cbcNode = JsonNode.Parse(Convert.FromBase64String(cbcValid))!.AsObject();
        var mac = cbcNode["mac"]!.GetValue<string>();
        cbcNode["mac"] = (mac[0] == 'a' ? 'b' : 'a') + mac[1..];
        var cbcTamperedMac = Convert.ToBase64String(Encoding.UTF8.GetBytes(cbcNode.ToJsonString()));
        var cbcCtx = CreateContext(cbcEncrypter, new Dictionary<string, string> { ["cbc_cookie"] = cbcTamperedMac });
        await new CookieMiddleware(ctx =>
        {
            Assert.False(ctx.HasCookie("cbc_cookie"));
            return Task.CompletedTask;
        }).InvokeAsync(cbcCtx);

        var validEncrypted = encrypter.EncryptString(CookieValuePrefix.Create("session", newKey) + "user-7");
        var rotatedEncrypted = oldEncrypter.EncryptString(CookieValuePrefix.Create("legacy", oldKey) + "old-val");
        var swappedEncrypted = encrypter.EncryptString(CookieValuePrefix.Create("source", newKey) + "stolen");

        var (context, responseFeature) = CreateStartingContext(encrypter, new Dictionary<string, string>
        {
            ["session"] = validEncrypted,
            ["legacy"] = rotatedEncrypted,
            ["swapped"] = swappedEncrypted,
            ["tampered"] = validEncrypted[..^4] + "AAAA",
            ["tampered_ct"] = CookiePayloadTamper.FlipBase64Field(validEncrypted, "value"),
            ["tampered_tag"] = CookiePayloadTamper.FlipBase64Field(validEncrypted, "tag"),
            ["plaintext"] = "raw-value",
            ["empty"] = string.Empty,
            [MaintenanceModeMiddleware.BypassCookie] = "maint-token",
            ["theme"] = "dark",
        });

        string? seenSession = null;
        string? seenLegacy = null;
        string? seenMaint = null;
        string? seenTheme = null;
        bool hasSwapped = true;
        bool hasTampered = true;
        bool hasTamperedCt = true;
        bool hasTamperedTag = true;
        bool hasPlaintext = true;
        bool hasEmpty = true;

        var middleware = new CookieMiddleware(ctx =>
        {
            seenSession = ctx.Cookie("session");
            seenLegacy = ctx.Cookie("legacy");
            seenMaint = ctx.Cookie(MaintenanceModeMiddleware.BypassCookie);
            seenTheme = ctx.Cookie("theme");
            hasSwapped = ctx.HasCookie("swapped");
            hasTampered = ctx.HasCookie("tampered");
            hasTamperedCt = ctx.HasCookie("tampered_ct");
            hasTamperedTag = ctx.HasCookie("tampered_tag");
            hasPlaintext = ctx.HasCookie("plaintext");
            hasEmpty = ctx.HasCookie("empty");

            ctx.QueueCookie("queued_secret", "top-secret");
            ctx.QueueCookie("theme", "light");
            ctx.ForgetCookie("old_cookie");
            ctx.Response.Cookies.Append("direct_secret", "direct-val");
            ctx.Response.Cookies.Append(
                [new KeyValuePair<string, string>("span_secret", "span-val")],
                new CookieOptions { Path = "/", HttpOnly = true });
            ctx.Response.Cookies.Delete("direct_deleted");
            ctx.AppendCookie(ctx.Cookies().Make("appended", "appended-val"));
            ctx.AppendCookie(ctx.Cookies().Forget("appended_del"));
            return Task.CompletedTask;
        }, options => options.Except.Add("theme"));

        await middleware.InvokeAsync(context);
        await responseFeature.FireOnStartingAsync();

        Assert.Equal("user-7", seenSession);
        Assert.Equal("old-val", seenLegacy);
        Assert.Equal("maint-token", seenMaint);
        Assert.Equal("dark", seenTheme);
        Assert.False(hasSwapped);
        Assert.False(hasTampered);
        Assert.False(hasTamperedCt);
        Assert.False(hasTamperedTag);
        Assert.False(hasPlaintext);
        Assert.False(hasEmpty);

        var setCookies = context.Response.Headers.SetCookie.ToArray();
        Assert.Contains(setCookies, header => header!.StartsWith("theme=light;", StringComparison.Ordinal));
        Assert.Contains(setCookies, header => header!.StartsWith("old_cookie=;", StringComparison.Ordinal));
        Assert.Contains(setCookies, header => header!.StartsWith("direct_deleted=;", StringComparison.Ordinal));
        Assert.Contains(setCookies, header => header!.StartsWith("appended_del=;", StringComparison.Ordinal));
        Assert.DoesNotContain(setCookies, header => header!.Contains("top-secret", StringComparison.Ordinal));
        Assert.DoesNotContain(setCookies, header => header!.Contains("direct-val", StringComparison.Ordinal));
        Assert.DoesNotContain(setCookies, header => header!.Contains("span-val", StringComparison.Ordinal));
        Assert.DoesNotContain(setCookies, header => header!.Contains("appended-val", StringComparison.Ordinal));

        var encryptedHeader = setCookies.Single(header => header!.StartsWith("queued_secret=", StringComparison.Ordinal))!;
        var rawCookieValue = Uri.UnescapeDataString(encryptedHeader.Split(';')[0]["queued_secret=".Length..]);
        var decrypted = encrypter.DecryptString(rawCookieValue);
        Assert.True(CookieValuePrefix.TryStrip("queued_secret", decrypted, encrypter.GetAllKeys(), out var plain));
        Assert.Equal("top-secret", plain);
    }

    [Fact]
    public async Task RejectsOversizedEncryptedCookiesAndMissingEncrypter()
    {
        var encrypter = new Encrypter(Encrypter.GenerateKey());
        var context = CreateContext(encrypter);
        var middleware = new CookieMiddleware(ctx =>
        {
            ctx.QueueCookie("huge", new string('x', 3200));
            return Task.CompletedTask;
        });

        var sizeError = await Assert.ThrowsAsync<InvalidOperationException>(() => middleware.InvokeAsync(context));
        Assert.Contains("4096", sizeError.Message, StringComparison.Ordinal);

        var servicesWithoutEncrypter = new ServiceCollection()
            .AddScoped<ICookieJar>(_ => new CookieJar(new CookieDefaultsOptions { Secure = false }))
            .BuildServiceProvider();
        var missingEncrypterContext = new DefaultHttpContext { RequestServices = servicesWithoutEncrypter };
        await Assert.ThrowsAsync<InvalidOperationException>(() => middleware.InvokeAsync(missingEncrypterContext));
    }

    [Fact]
    public async Task SupportsDisabledEncryptionAndCanonicalRequestCookieHashing()
    {
        var services = new ServiceCollection()
            .AddScoped<ICookieJar>(_ => new CookieJar(new CookieDefaultsOptions { Secure = false }))
            .BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        var responseFeature = new StartingHttpResponseFeature();
        context.Features.Set<IHttpResponseFeature>(responseFeature);
        context.Request.Headers.Cookie = "b=2; a=1";

        var middleware = new CookieMiddleware(ctx =>
        {
            Assert.Equal("1", ctx.Cookie("a"));
            Assert.Equal("2", ctx.Cookie("b"));
            ctx.QueueCookie("plain_out", "visible");
            ctx.Response.Cookies.Append("manual_del", string.Empty, new CookieOptions { Expires = DateTimeOffset.UnixEpoch });
            return Task.CompletedTask;
        }, options => options.Encrypt = false);

        await middleware.InvokeAsync(context);
        await responseFeature.FireOnStartingAsync();

        var setCookies = context.Response.Headers.SetCookie.ToArray();
        Assert.Contains(setCookies, header => header!.StartsWith("plain_out=visible;", StringComparison.Ordinal));

        var feature1 = new DecryptedRequestCookiesFeature(new Dictionary<string, string> { ["b"] = "2", ["a"] = "1" });
        var feature2 = new DecryptedRequestCookiesFeature(new Dictionary<string, string> { ["a"] = "1", ["b"] = "2" });
        Assert.Equal(feature1.ComputeCanonicalHash(), feature2.ComputeCanonicalHash());
        Assert.Equal(2, feature1.Cookies.Count);
        Assert.Equal(["a", "b"], feature1.Cookies.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
        Assert.Equal("1", feature1.Cookies["a"]);
        Assert.Null(feature1.Cookies["missing"]);
        Assert.True(feature1.Cookies.TryGetValue("b", out var bValue));
        Assert.Equal("2", bValue);
        Assert.Equal(2, ((System.Collections.IEnumerable)feature1.Cookies).Cast<object>().Count());
        Assert.Throws<NotSupportedException>(() => feature1.Cookies = feature2.Cookies);
        Assert.Null(new DecryptedRequestCookiesFeature(new Dictionary<string, string>()).ComputeCanonicalHash());
    }

    [Fact]
    public async Task TreatsHostileInvalidUtf8AndLoneSurrogateCookiesAsAbsent()
    {
        var encrypter = new Encrypter(Encrypter.GenerateKey());
        var loneSurrogate = Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"iv\":\"\\ud800\"}"));
        var rawInvalidValue = Convert.ToBase64String([.. "{\"iv\":\""u8, 0xFF, .. "\"}"u8]);
        var rawInvalidProperty = Convert.ToBase64String([.. "{\""u8, 0xFF, .. "\":\"a\"}"u8]);

        var context = CreateContext(encrypter, new Dictionary<string, string>
        {
            ["lone"] = loneSurrogate,
            ["bad_val"] = rawInvalidValue,
            ["bad_key"] = rawInvalidProperty,
        });

        var middleware = new CookieMiddleware(ctx =>
        {
            Assert.False(ctx.HasCookie("lone"));
            Assert.False(ctx.HasCookie("bad_val"));
            Assert.False(ctx.HasCookie("bad_key"));
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreservesDistinctPathCookiesWhenDeletingRootPathInBothOrders(bool forgetFirst)
    {
        var encrypter = new Encrypter(Encrypter.GenerateKey());
        var (context, responseFeature) = CreateStartingContext(encrypter);
        var middleware = new CookieMiddleware(ctx =>
        {
            if (forgetFirst)
            {
                ctx.ForgetCookie("theme", path: "/");
                ctx.QueueCookie("theme", "light", path: "/admin");
            }
            else
            {
                ctx.QueueCookie("theme", "light", path: "/admin");
                ctx.ForgetCookie("theme", path: "/");
            }
            return Task.CompletedTask;
        }, options => options.Except.Add("theme"));
        await middleware.InvokeAsync(context);
        await responseFeature.FireOnStartingAsync();

        var headers = context.Response.Headers.SetCookie.ToArray();
        Assert.Equal(2, headers.Length);
        Assert.Contains(headers, h => h!.Contains("theme=light", StringComparison.Ordinal) && h.Contains("path=/admin", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(headers, h => h!.StartsWith("theme=;", StringComparison.Ordinal) && h.Contains("path=/;", StringComparison.OrdinalIgnoreCase));

        var directContext = CreateContext(encrypter);
        var directMiddleware = new CookieMiddleware(ctx =>
        {
            var admin = ctx.Cookies().Make("theme", "light", path: "/admin");
            var rootDelete = ctx.Cookies().Forget("theme", path: "/");
            ctx.AppendCookie(forgetFirst ? rootDelete : admin);
            ctx.AppendCookie(forgetFirst ? admin : rootDelete);
            return Task.CompletedTask;
        }, options => options.Except.Add("theme"));
        await directMiddleware.InvokeAsync(directContext);
        Assert.Equal(2, directContext.Response.Headers.SetCookie.Count);
    }

    [Fact]
    public void CanonicalHashPreventsNewlineCookieForgery()
    {
        var victim = new DecryptedRequestCookiesFeature(new Dictionary<string, string>
        {
            ["a"] = "1",
            ["b"] = "2",
        });
        var forged = new DecryptedRequestCookiesFeature(new Dictionary<string, string>
        {
            ["a"] = "1\nb=2",
        });

        Assert.NotEqual(victim.ComputeCanonicalHash(), forged.ComputeCanonicalHash());
    }

    [Fact]
    public void ThrowsWhenQueueingOrForgettingWithoutUseCookies()
    {
        var services = new ServiceCollection()
            .AddScoped<ICookieJar>(_ => new CookieJar(new CookieDefaultsOptions { Secure = false }))
            .BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };

        var queueError = Assert.Throws<InvalidOperationException>(() => context.QueueCookie("a", "1"));
        Assert.Contains("UseCookies", queueError.Message, StringComparison.Ordinal);

        var forgetError = Assert.Throws<InvalidOperationException>(() => context.ForgetCookie("a"));
        Assert.Contains("UseCookies", forgetError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RejectsOversizedEncryptedCookieAtQueueTime()
    {
        var encrypter = new Encrypter(Encrypter.GenerateKey());
        var context = CreateContext(encrypter);
        InvalidOperationException? thrownInAction = null;

        var middleware = new CookieMiddleware(ctx =>
        {
            thrownInAction = Assert.Throws<InvalidOperationException>(() => ctx.QueueCookie("huge", new string('x', 2500)));
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);
        Assert.NotNull(thrownInAction);
        Assert.Contains("4096", thrownInAction.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SupportsTrailingWildcardPrefixInExcept()
    {
        var options = new CookieEncryptionOptions();
        options.Except.Add(".AspNetCore.Cookies*");

        Assert.True(options.IsExcepted(".AspNetCore.Cookies"));
        Assert.True(options.IsExcepted(".AspNetCore.CookiesC1"));
        Assert.True(options.IsExcepted(".AspNetCore.CookiesC2"));
        Assert.False(options.IsExcepted(".AspNetCore.Other"));
    }

    [Fact]
    public async Task RunningCookieMiddlewareTwiceIsIdempotentPerRequest()
    {
        var key = Encrypter.GenerateKey();
        var encrypter = new Encrypter(key);
        var validEncrypted = encrypter.EncryptString(CookieValuePrefix.Create("session", key) + "user-9");
        var (context, responseFeature) = CreateStartingContext(encrypter, new Dictionary<string, string> { ["session"] = validEncrypted });

        string? seen = null;
        var inner = new CookieMiddleware(ctx =>
        {
            seen = ctx.Cookie("session");
            ctx.QueueCookie("out_cookie", "val");
            return Task.CompletedTask;
        });
        var outer = new CookieMiddleware(ctx => inner.InvokeAsync(ctx));

        await outer.InvokeAsync(context);
        await responseFeature.FireOnStartingAsync();

        Assert.Equal("user-9", seen);
        Assert.Single(context.Response.Headers.SetCookie);
    }

    [Fact]
    public async Task ForeignPlaintextCookiesDoNotIncrementEncryptionErrorsMetric()
    {
        var encrypter = new Encrypter(Encrypter.GenerateKey());
        var context = CreateContext(encrypter, new Dictionary<string, string>
        {
            ["_ga"] = "GA1.1.123456.789",
            ["consent"] = Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"consent\":true}")),
        });

        long errorCount = 0;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == EncryptionTelemetry.SourceName && instrument.Name == "encryption.errors")
                meterListener.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, measurement, _, _) => Interlocked.Add(ref errorCount, measurement));
        listener.Start();

        var middleware = new CookieMiddleware(ctx =>
        {
            Assert.False(ctx.HasCookie("_ga"));
            Assert.False(ctx.HasCookie("consent"));
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);
        Assert.Equal(0, Interlocked.Read(ref errorCount));
    }

    [Fact]
    public async Task DoesNotFlushBeforeOnStartingAndPreservesCookiesAcrossResponseClear()
    {
        var encrypter = new Encrypter(Encrypter.GenerateKey());
        var (context, responseFeature) = CreateStartingContext(encrypter);

        var middleware = new CookieMiddleware(ctx =>
        {
            ctx.QueueCookie("kept", "after-clear");
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);

        Assert.Equal(0, context.Response.Headers.SetCookie.Count);

        context.Response.Clear();
        await responseFeature.FireOnStartingAsync();

        var header = Assert.Single(context.Response.Headers.SetCookie);
        Assert.StartsWith("kept=", header!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ChildScopeCookieJarReportsUnattachedScopeMessage()
    {
        var encrypter = new Encrypter(Encrypter.GenerateKey());
        var services = new ServiceCollection()
            .AddSingleton<IEncrypter>(encrypter)
            .AddScoped<ICookieJar>(_ => new CookieJar(new CookieDefaultsOptions { Secure = false }, TimeProvider.System, requireMiddleware: true))
            .BuildServiceProvider();
        using var requestScope = services.CreateScope();
        var context = new DefaultHttpContext { RequestServices = requestScope.ServiceProvider };
        var responseFeature = new StartingHttpResponseFeature();
        context.Features.Set<IHttpResponseFeature>(responseFeature);

        InvalidOperationException? childError = null;
        var middleware = new CookieMiddleware(ctx =>
        {
            using var childScope = ctx.RequestServices.CreateScope();
            var childJar = childScope.ServiceProvider.GetRequiredService<ICookieJar>();
            childError = Assert.Throws<InvalidOperationException>(() => childJar.Queue("child", "val"));
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);
        Assert.NotNull(childError);
        Assert.DoesNotContain("is not active", childError.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("request scope", childError.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task EncryptedCookiesAllowCjkAndJsonPayloadsThatExceedPlaintextUrlEncodedLimit()
    {
        var encrypter = new Encrypter(Encrypter.GenerateKey());
        var cjk = new string('漢', 460);
        var json = "{" + string.Join(",", Enumerable.Range(0, 195).Select(i => $"\"k{i:D2}\":\"v\"")) + "}";
        Assert.True(Uri.EscapeDataString(cjk).Length > HttpCookie.MaxNameAndValueBytes);
        Assert.True(Uri.EscapeDataString(json).Length > HttpCookie.MaxNameAndValueBytes);

        var (context, responseFeature) = CreateStartingContext(encrypter);
        var middleware = new CookieMiddleware(ctx =>
        {
            ctx.QueueCookie("cjk", cjk);
            ctx.QueueCookie("json", json);
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);
        await responseFeature.FireOnStartingAsync();

        var headers = context.Response.Headers.SetCookie.ToArray();
        Assert.Equal(2, headers.Length);
        var cjkRaw = Uri.UnescapeDataString(headers.Single(h => h!.StartsWith("cjk=", StringComparison.Ordinal))!.Split(';')[0]["cjk=".Length..]);
        var jsonRaw = Uri.UnescapeDataString(headers.Single(h => h!.StartsWith("json=", StringComparison.Ordinal))!.Split(';')[0]["json=".Length..]);
        Assert.True(CookieValuePrefix.TryStrip("cjk", encrypter.DecryptString(cjkRaw), encrypter.GetAllKeys(), out var decodedCjk));
        Assert.True(CookieValuePrefix.TryStrip("json", encrypter.DecryptString(jsonRaw), encrypter.GetAllKeys(), out var decodedJson));
        Assert.Equal(cjk, decodedCjk);
        Assert.Equal(json, decodedJson);

        // Plaintext size limit still applies when excepted or encryption is off (4095 allowed, 4096 rejected).
        var (exceptedContext, _) = CreateStartingContext(encrypter);
        var exceptedMiddleware = new CookieMiddleware(ctx =>
        {
            ctx.QueueCookie("n", new string('a', 4095), path: "/some/long/path", domain: "example.test", secure: true, httpOnly: true);
            Assert.Throws<ArgumentException>(() => ctx.QueueCookie("n", new string('a', 4096)));
            Assert.Throws<ArgumentException>(() => ctx.QueueCookie("cjk", cjk));
            return Task.CompletedTask;
        }, options =>
        {
            options.Except.Add("n");
            options.Except.Add("cjk");
        });
        await exceptedMiddleware.InvokeAsync(exceptedContext);

        // Direct AppendCookie without UseCookies also enforces plaintext size limit.
        var bareContext = new DefaultHttpContext();
        Assert.Throws<ArgumentException>(() => bareContext.AppendCookie(new HttpCookie("cjk", cjk, secure: false)));
    }

    [Fact]
    public async Task DirectDeleteSetsSecureAndHostPrefixAttributes()
    {
        var encrypter = new Encrypter(Encrypter.GenerateKey());
        var (context, _) = CreateStartingContext(encrypter);
        var middleware = new CookieMiddleware(ctx =>
        {
            ctx.Response.Cookies.Delete("__Host-sid");
            ctx.Response.Cookies.Delete("__Secure-sid");
            ctx.Response.Cookies.Delete("__host-lower");
            ctx.Response.Cookies.Delete("__secure-lower");
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);

        var headers = context.Response.Headers.SetCookie.ToArray();
        var hostHeader = headers.Single(h => h!.StartsWith("__Host-sid=", StringComparison.Ordinal))!;
        Assert.Contains("secure", hostHeader, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/", hostHeader, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("domain=", hostHeader, StringComparison.OrdinalIgnoreCase);

        var secureHeader = headers.Single(h => h!.StartsWith("__Secure-sid=", StringComparison.Ordinal))!;
        Assert.Contains("secure", secureHeader, StringComparison.OrdinalIgnoreCase);

        var hostLower = headers.Single(h => h!.StartsWith("__host-lower=", StringComparison.Ordinal))!;
        Assert.Contains("secure", hostLower, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/", hostLower, StringComparison.OrdinalIgnoreCase);

        var secureLower = headers.Single(h => h!.StartsWith("__secure-lower=", StringComparison.Ordinal))!;
        Assert.Contains("secure", secureLower, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CustomEncrypterEncryptsOnceAndMeasuresActualEncryptedSize()
    {
        var customEncrypter = new CountingCompactEncrypter();
        var (context, responseFeature) = CreateStartingContext(customEncrypter);
        var fitsCompact = new string('a', 2500);
        var tooLargeCompact = new string('b', 4100);

        var middleware = new CookieMiddleware(ctx =>
        {
            // 2500 bytes exceeds built-in Encrypter prediction (~2170), but fits under customEncrypter.
            ctx.QueueCookie("compact", fitsCompact);
            Assert.Equal(1, customEncrypter.EncryptCalls);

            // Oversized under customEncrypter still fails at queue time.
            Assert.Throws<InvalidOperationException>(() => ctx.QueueCookie("too_big", tooLargeCompact));
            Assert.Equal(2, customEncrypter.EncryptCalls);

            // Direct append encrypts once and measures actual encrypted size.
            ctx.Response.Cookies.Append("direct_compact", fitsCompact);
            Assert.Equal(3, customEncrypter.EncryptCalls);
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);
        await responseFeature.FireOnStartingAsync();

        // Flushing queued cookie must not encrypt a second time.
        Assert.Equal(3, customEncrypter.EncryptCalls);
        Assert.Equal(2, context.Response.Headers.SetCookie.Count);
    }

    [Fact]
    public void RejectsLoneWildcardInExceptAndPointsToEncryptFalse()
    {
        var options = new CookieEncryptionOptions();
        options.Except.Add("*");

        var error = Assert.Throws<ArgumentException>(() => options.IsExcepted("any"));
        Assert.Contains("Encrypt = false", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LiveListCustomCookieJarFlushesWithoutCollectionModifiedError()
    {
        var encrypter = new Encrypter(Encrypter.GenerateKey());
        var services = new ServiceCollection()
            .AddSingleton<IEncrypter>(encrypter)
            .AddScoped<ICookieJar>(_ => new LiveListCookieJar())
            .BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        var responseFeature = new StartingHttpResponseFeature();
        context.Features.Set<IHttpResponseFeature>(responseFeature);

        var middleware = new CookieMiddleware(ctx =>
        {
            ctx.QueueCookie("first", "v1");
            ctx.QueueCookie("second", "v2");
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);
        await responseFeature.FireOnStartingAsync();

        var setCookies = context.Response.Headers.SetCookie.ToArray();
        Assert.Equal(2, setCookies.Length);
        Assert.Contains(setCookies, h => h!.StartsWith("first=", StringComparison.Ordinal));
        Assert.Contains(setCookies, h => h!.StartsWith("second=", StringComparison.Ordinal));
    }

    private static (DefaultHttpContext Context, StartingHttpResponseFeature ResponseFeature) CreateStartingContext(
        IEncrypter encrypter,
        Dictionary<string, string>? incoming = null)
    {
        var context = CreateContext(encrypter, incoming);
        var responseFeature = new StartingHttpResponseFeature();
        context.Features.Set<IHttpResponseFeature>(responseFeature);
        return (context, responseFeature);
    }

    private static DefaultHttpContext CreateContext(IEncrypter encrypter, Dictionary<string, string>? incoming = null)
    {
        var services = new ServiceCollection()
            .AddSingleton(encrypter)
            .AddScoped<ICookieJar>(_ => new CookieJar(new CookieDefaultsOptions { Secure = false }))
            .BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        if (incoming is not null)
        {
            context.Request.Headers.Cookie = string.Join("; ",
                incoming.Select(pair => $"{pair.Key}={Uri.EscapeDataString(pair.Value)}"));
        }

        return context;
    }

    private sealed class StartingHttpResponseFeature : HttpResponseFeature
    {
        private readonly List<(Func<object, Task> Callback, object State)> callbacks = [];
        private bool started;

        public override bool HasStarted => started;

        public override void OnStarting(Func<object, Task> callback, object state) =>
            callbacks.Add((callback, state));

        public async Task FireOnStartingAsync()
        {
            if (started)
                return;

            for (var i = callbacks.Count - 1; i >= 0; i--)
                await callbacks[i].Callback(callbacks[i].State).ConfigureAwait(false);
            started = true;
        }
    }

    private sealed class LiveListCookieJar : ICookieJar
    {
        private readonly List<HttpCookie> live = [];

        public HttpCookie Make(
            string name, string value, TimeSpan? lifetime = null, string? path = null, string? domain = null,
            bool? secure = null, bool? httpOnly = null, SameSiteMode? sameSite = null) =>
            new(name, value, path: path ?? "/", domain: domain, secure: secure ?? false, httpOnly: httpOnly ?? true, sameSite: sameSite ?? SameSiteMode.Lax);

        public HttpCookie Forever(
            string name, string value, string? path = null, string? domain = null,
            bool? secure = null, bool? httpOnly = null, SameSiteMode? sameSite = null) =>
            Make(name, value, CookieJar.ForeverDuration, path, domain, secure, httpOnly, sameSite);

        public HttpCookie Forget(string name, string? path = null, string? domain = null) =>
            new(name, string.Empty, expires: DateTimeOffset.UnixEpoch, maxAge: TimeSpan.Zero, path: path ?? "/", domain: domain, secure: false, isDeletion: true);

        public void Queue(HttpCookie cookie)
        {
            Unqueue(cookie.Name, cookie.Path);
            live.Add(cookie);
        }

        public void Queue(
            string name, string value, TimeSpan? lifetime = null, string? path = null, string? domain = null,
            bool? secure = null, bool? httpOnly = null, SameSiteMode? sameSite = null) =>
            Queue(Make(name, value, lifetime, path, domain, secure, httpOnly, sameSite));

        public void Expire(string name, string? path = null, string? domain = null) =>
            Queue(Forget(name, path, domain));

        public void Unqueue(string name, string? path = null) =>
            live.RemoveAll(c => string.Equals(c.Name, name, StringComparison.Ordinal)
                && (path is null || string.Equals(c.Path, path, StringComparison.Ordinal)));

        public bool HasQueued(string name, string? path = null) =>
            live.Any(c => string.Equals(c.Name, name, StringComparison.Ordinal)
                && (path is null || string.Equals(c.Path, path, StringComparison.Ordinal)));

        public HttpCookie? Queued(string name, string? path = null) =>
            live.LastOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal)
                && (path is null || string.Equals(c.Path, path, StringComparison.Ordinal)));

        public IReadOnlyList<HttpCookie> GetQueuedCookies() => live;
    }
}
