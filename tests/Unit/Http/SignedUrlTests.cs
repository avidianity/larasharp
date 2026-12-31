using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Http.Routing;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Core;
using Microsoft.Extensions.Options;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using Xunit;

namespace Larasharp.Tests.Unit.Http;

[SuppressMessage("Usage", "CA2234:Pass system uri objects instead of strings", Justification = "Unit tests exercise both string and Uri signing overloads directly.")]
public sealed class SignedUrlTests
{
    private static Secret RandomBase64Key() =>
        new("base64:" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));

    private static SignedUrlGenerator CreateGenerator(
        Secret? key = null,
        IReadOnlyList<Secret>? previousKeys = null,
        string[]? defaultIgnored = null,
        TimeProvider? timeProvider = null,
        SettingsStore? applicationOptions = null) =>
        new(
            new SignedUrlOptions
            {
                Key = key ?? RandomBase64Key(),
                PreviousKeys = previousKeys ?? [],
                DefaultIgnoredQueryParameters = defaultIgnored ?? [],
            },
            timeProvider,
            applicationOptions);

    [Fact]
    public void SignAndVerifySupportAbsoluteRelativeUriUrlFragmentsAndEncoding()
    {
        var generator = CreateGenerator();

        var signed = generator.Sign("https://EXAMPLE.COM:443/invitations/42?name=Jane%20Doe&tag=a&tag=b#details");
        Assert.StartsWith("https://example.com/invitations/42?name=Jane%20Doe&tag=a&tag=b&signature=", signed, StringComparison.Ordinal);
        Assert.EndsWith("#details", signed, StringComparison.Ordinal);
        Assert.True(generator.HasValidSignature(signed));
        Assert.True(generator.HasValidSignature(signed[..^"#details".Length]));
        Assert.False(generator.HasValidSignature(signed, absolute: false));

        var noQuerySigned = generator.Sign("https://example.com");
        Assert.StartsWith("https://example.com/?signature=", noQuerySigned, StringComparison.Ordinal);
        Assert.True(generator.HasValidSignature(noQuerySigned));

        var uriSigned = generator.Sign(new Uri("http://example.com:8080/items?page=2"));
        Assert.True(generator.HasValidSignature(uriSigned));

        var urlSigned = generator.Sign(Url.Of("https://example.com/reports/q1?format=csv"));
        Assert.True(generator.HasValidSignature(urlSigned));

        var relativeFromAbsolute = generator.Sign("https://example.com/downloads/report.pdf?v=2#top", absolute: false);
        Assert.StartsWith("/downloads/report.pdf?v=2&signature=", relativeFromAbsolute, StringComparison.Ordinal);
        Assert.EndsWith("#top", relativeFromAbsolute, StringComparison.Ordinal);
        Assert.True(generator.HasValidSignature(relativeFromAbsolute, absolute: false));
        Assert.True(generator.HasValidSignature("https://other.host.test:9443" + relativeFromAbsolute, absolute: false));
        Assert.False(generator.HasValidSignature(relativeFromAbsolute, absolute: true));

        var relativeBare = generator.Sign("downloads/guide.pdf", absolute: false);
        Assert.StartsWith("/downloads/guide.pdf?signature=", relativeBare, StringComparison.Ordinal);
        Assert.True(generator.HasValidSignature(relativeBare, absolute: false));

        var relativeRootQuery = generator.Sign("?a=1", absolute: false);
        Assert.StartsWith("/?a=1&signature=", relativeRootQuery, StringComparison.Ordinal);
        Assert.True(generator.HasValidSignature(relativeRootQuery, absolute: false));

        var relativeUri = generator.Sign(new Uri("/assets/logo.png", UriKind.Relative), absolute: false);
        Assert.True(generator.HasValidSignature(relativeUri, absolute: false));

        var relativeUrl = generator.Sign(Url.Of("https://example.com/assets/logo.png"), absolute: false);
        Assert.Equal(relativeUri, relativeUrl);
    }

    [Fact]
    public void TemporarySignHonorsClockExpirationBoundaryAndRejectsMalformedExpires()
    {
        var clock = new Clock();
        var start = new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero);
        clock.Freeze(start);
        var generator = CreateGenerator(timeProvider: clock);

        var bySpan = generator.TemporarySign("https://example.com/reset?user=7", TimeSpan.FromSeconds(60));
        var byDate = generator.TemporarySign("https://example.com/reset?user=7", start.AddSeconds(60));
        Assert.Equal(bySpan, byDate);

        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.True(generator.HasValidSignature(bySpan));
        Assert.False(generator.HasValidSignature(bySpan + "&expires=9999999999"));

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.False(generator.HasValidSignature(bySpan));

        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.False(generator.HasValidSignature(bySpan));

        var sig = new string('a', 64);
        Assert.False(generator.HasValidSignature($"https://example.com/reset?expires=not-a-number&signature={sig}"));
        Assert.False(generator.HasValidSignature($"https://example.com/reset?expires=&signature={sig}"));
        Assert.False(generator.HasValidSignature($"https://example.com/reset?expires=+9999999999&signature={sig}"));
        Assert.False(generator.HasValidSignature($"https://example.com/reset?expires&signature={sig}"));
        Assert.False(generator.HasValidSignature($"https://example.com/reset?expires=%ZZ&signature={sig}"));
    }

    [Fact]
    public void HasValidSignatureRejectsAllTamperingAndMalformedInputs()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero));
        var generator = CreateGenerator(timeProvider: clock);

        var signed = generator.TemporarySign("https://example.com/files/doc?id=10&kind=pdf", TimeSpan.FromMinutes(10));
        Assert.True(generator.HasValidSignature(signed));

        Assert.False(generator.HasValidSignature(signed.Replace("/files/doc", "/files/other", StringComparison.Ordinal)));
        Assert.False(generator.HasValidSignature(signed.Replace("id=10", "id=11", StringComparison.Ordinal)));
        Assert.False(generator.HasValidSignature(signed + "&admin=true"));
        Assert.False(generator.HasValidSignature(signed.Replace("kind=pdf&", string.Empty, StringComparison.Ordinal)));
        Assert.False(generator.HasValidSignature(signed.Replace("https://", "http://", StringComparison.Ordinal)));
        Assert.False(generator.HasValidSignature(signed.Replace("example.com", "evil.com", StringComparison.Ordinal)));
        Assert.False(generator.HasValidSignature(signed.Replace("example.com", "example.com:8443", StringComparison.Ordinal)));

        var futureExpires = clock.Now().AddHours(1).ToUnixTimeSeconds();
        var currentExpires = clock.Now().AddMinutes(10).ToUnixTimeSeconds();
        Assert.False(generator.HasValidSignature(signed.Replace(
            $"expires={currentExpires}",
            $"expires={futureExpires}",
            StringComparison.Ordinal)));

        var flipped = signed[..^1] + (signed[^1] == '0' ? '1' : '0');
        Assert.False(generator.HasValidSignature(flipped));
        Assert.False(generator.HasValidSignature(signed[..^2]));
        Assert.False(generator.HasValidSignature(signed[..^1] + "z"));
        Assert.False(generator.HasValidSignature(signed + "&signature=" + new string('0', 64)));
        Assert.False(generator.HasValidSignature("https://example.com/files/doc?id=10"));
        Assert.False(generator.HasValidSignature("https://example.com/files/doc?signature"));
        Assert.False(generator.HasValidSignature("https://example.com/files/doc?signature=%ZZ"));
        Assert.False(generator.HasValidSignature("https://example.com/files/doc?%ZZ=1&signature=" + new string('a', 64)));
        Assert.False(generator.HasValidSignature("https://example.com/files/doc?%E0%A4%A=1&signature=" + new string('a', 64)));
        Assert.False(generator.HasValidSignature("https://example.com/files/doc?id=%&signature=" + new string('a', 64)));
        Assert.False(generator.HasValidSignature("https://example.com/files/doc?signature=%2"));
        Assert.False(generator.HasValidSignature("https://example.com/files/doc?expires=%2&signature=" + new string('a', 64)));
        Assert.False(generator.HasValidSignature(""));
        Assert.False(generator.HasValidSignature("   "));
        Assert.False(generator.HasValidSignature("//example.com/files/doc?signature=" + new string('a', 64), absolute: false));
        Assert.False(generator.HasValidSignature("http:///files/doc?signature=" + new string('a', 64), absolute: true));
    }

    [Fact]
    public void IgnoreQueryStripsAllowedParametersWithoutBypassingReservedParameters()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero));
        var generator = CreateGenerator(defaultIgnored: ["fbclid", "signature", "expires"], timeProvider: clock);

        var signed = generator.TemporarySign("https://example.com/share?id=5", TimeSpan.FromMinutes(5));
        var withTrailing = signed + "&utm_source=email&fbclid=abc123";
        var withLeading = signed.Replace("?id=5", "?utm_source=email&fbclid=abc123&id=5", StringComparison.Ordinal);

        Assert.False(generator.HasValidSignature(withTrailing));
        Assert.True(generator.HasValidSignature(withTrailing, ignoreQuery: ["", "utm_source"]));
        Assert.True(generator.HasValidSignature(withLeading, ignoreQuery: ["utm_source"]));
        Assert.False(generator.HasValidSignature(withTrailing + "&injected=1", ignoreQuery: ["utm_source"]));
        Assert.False(generator.HasValidSignature(withTrailing.Replace("id=5", "id=6", StringComparison.Ordinal), ignoreQuery: ["utm_source"]));

        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.False(generator.HasValidSignature(signed, ignoreQuery: ["expires", "signature"]));
    }

    [Fact]
    public void ReservedParametersAndInvalidUrlsThrowArgumentException()
    {
        var generator = CreateGenerator();

        Assert.Throws<ArgumentException>(() => generator.Sign("https://example.com/a?signature=123"));
        Assert.Throws<ArgumentException>(() => generator.Sign("https://example.com/a?Signature=123"));
        Assert.Throws<ArgumentException>(() => generator.Sign("https://example.com/a?expires=123"));
        Assert.Throws<ArgumentException>(() => generator.TemporarySign("https://example.com/a?signature=123", TimeSpan.FromMinutes(1)));
        Assert.Throws<ArgumentException>(() => generator.TemporarySign("https://example.com/a?expires=123", TimeSpan.FromMinutes(1)));
        Assert.Throws<ArgumentException>(() => generator.Sign("/relative/path", absolute: true));
        Assert.Throws<ArgumentException>(() => generator.Sign("   "));
        Assert.Throws<ArgumentException>(() => generator.Sign("http:///missing-host"));
        Assert.Throws<ArgumentException>(() => generator.Sign("//protocol-relative/path", absolute: false));
        Assert.Throws<ArgumentNullException>(() => generator.Sign((Uri)null!));
        Assert.Throws<ArgumentNullException>(() => generator.Sign((Url)null!));
        Assert.Throws<ArgumentNullException>(() => generator.HasValidSignature((string)null!));
        Assert.Throws<ArgumentNullException>(() => generator.HasValidSignature((HttpRequest)null!));
        Assert.Throws<ArgumentNullException>(() => new SignedUrlGenerator((SignedUrlOptions)null!));
        Assert.Throws<ArgumentNullException>(() => new SignedUrlGenerator((IOptions<SignedUrlOptions>)null!));
    }

    [Fact]
    public void KeyFormatsRotationValidationAndSettingsFallbackWork()
    {
        var keyBytes = RandomNumberGenerator.GetBytes(32);
        var base64Prefixed = new Secret("base64:" + Convert.ToBase64String(keyBytes));
        var rawBase64 = new Secret(Convert.ToBase64String(keyBytes));
        var hexKey = new Secret(Convert.ToHexStringLower(keyBytes));
        var utf8Key = new Secret("my-utf8-signing-key-with-plenty-of-entropy");
        var utf8MultipleOfFour = new Secret("utf8-secret-key-1234");
        var sixteenCharAsciiKey = new Secret("abcdefghijklmnop");

        var byPrefixed = CreateGenerator(key: base64Prefixed).Sign("https://example.com/same");
        var byRawBase64 = CreateGenerator(key: rawBase64).Sign("https://example.com/same");
        var byHex = CreateGenerator(key: hexKey).Sign("https://example.com/same");
        Assert.Equal(byPrefixed, byRawBase64);
        Assert.Equal(byPrefixed, byHex);

        Assert.True(CreateGenerator(key: utf8Key).HasValidSignature(CreateGenerator(key: utf8Key).Sign("https://example.com/utf8")));
        Assert.True(CreateGenerator(key: utf8MultipleOfFour).HasValidSignature(CreateGenerator(key: utf8MultipleOfFour).Sign("https://example.com/utf8-20")));
        Assert.True(CreateGenerator(key: sixteenCharAsciiKey).HasValidSignature(CreateGenerator(key: sixteenCharAsciiKey).Sign("https://example.com/ascii16")));

        var oldKey = RandomBase64Key();
        var newKey = RandomBase64Key();
        var unrelatedKey = RandomBase64Key();

        var signedWithOld = CreateGenerator(key: oldKey).Sign("https://example.com/rotate");
        var rotated = CreateGenerator(key: newKey, previousKeys: [oldKey]);
        Assert.True(rotated.HasValidSignature(signedWithOld));
        Assert.False(CreateGenerator(key: unrelatedKey).HasValidSignature(signedWithOld));

        var missing = new SignedUrlGenerator(new SignedUrlOptions());
        Assert.Throws<InvalidOperationException>(() => missing.Sign("https://example.com/fail"));
        Assert.Throws<InvalidOperationException>(() => missing.TemporarySign("https://example.com/fail", TimeSpan.FromMinutes(1)));
        Assert.Throws<InvalidOperationException>(() => missing.HasValidSignature(signedWithOld));

        Assert.Throws<InvalidOperationException>(() => CreateGenerator(key: new Secret("   ")).Sign("https://example.com/fail"));
        Assert.Throws<InvalidOperationException>(() => CreateGenerator(key: new Secret("too-short")).Sign("https://example.com/fail"));
        Assert.Throws<InvalidOperationException>(() => CreateGenerator(key: new Secret("base64:not!valid!base64")).Sign("https://example.com/fail"));
        Assert.Throws<InvalidOperationException>(() => CreateGenerator(key: new Secret("base64:" + Convert.ToBase64String(new byte[8]))).Sign("https://example.com/fail"));
        Assert.Throws<InvalidOperationException>(() => CreateGenerator(key: newKey, previousKeys: [new Secret("short")]).HasValidSignature(signedWithOld));

        VerifySettingsFallback(oldKey, newKey);
    }

    [Fact]
    public void HttpRequestAndExtensionsHandlePathBaseMissingHostAndInvalidSignatureException()
    {
        var generator = CreateGenerator();
        var services = new ServiceCollection();
        services.AddSingleton<ISignedUrlGenerator>(generator);
        using var provider = services.BuildServiceProvider();

        var signedAbs = generator.Sign("https://app.example.com/base/items?k=1");
        var absQuery = signedAbs[(signedAbs.IndexOf('?', StringComparison.Ordinal))..];
        var absContext = new DefaultHttpContext { RequestServices = provider };
        absContext.Request.Scheme = "https";
        absContext.Request.Host = new HostString("app.example.com");
        absContext.Request.PathBase = "/base";
        absContext.Request.Path = "/items";
        absContext.Request.QueryString = new QueryString(absQuery + "&utm_source=x");

        Assert.False(absContext.Request.HasValidSignature());
        Assert.True(absContext.Request.HasValidSignatureWhileIgnoring("utm_source"));
        Assert.True(absContext.Request.HasValidSignatureWhileIgnoring(["utm_source"], absolute: true));
        Assert.False(absContext.Request.HasValidRelativeSignature());

        var signedRel = generator.Sign("/base/items?k=1", absolute: false);
        var relQuery = signedRel[(signedRel.IndexOf('?', StringComparison.Ordinal))..];
        var relContext = new DefaultHttpContext { RequestServices = provider };
        relContext.Request.PathBase = "/base";
        relContext.Request.Path = "/items";
        relContext.Request.QueryString = new QueryString(relQuery);
        Assert.True(relContext.Request.HasValidRelativeSignature());
        Assert.True(relContext.Request.HasValidSignature(absolute: false));
        Assert.False(relContext.Request.HasValidSignature(absolute: true));

        relContext.Request.QueryString = new QueryString(relQuery + "&utm_source=y");
        Assert.True(relContext.Request.HasValidRelativeSignatureWhileIgnoring("utm_source"));
        Assert.True(relContext.Request.HasValidSignatureWhileIgnoring(["utm_source"], absolute: false));

        var defaultError = new InvalidSignatureException();
        Assert.Equal(StatusCodes.Status403Forbidden, defaultError.StatusCode);
        Assert.Null(defaultError.Headers);
        Assert.Equal("Invalid signature.", defaultError.Message);
        Assert.True(typeof(InvalidSignatureException).IsDefined(typeof(DontReportAttribute), inherit: false));

        var blankError = new InvalidSignatureException(" ");
        Assert.Equal("Invalid signature.", blankError.Message);
        Assert.Equal("Custom failure.", new InvalidSignatureException("Custom failure.").Message);

        var inner = new InvalidOperationException("cause");
        var customError = new InvalidSignatureException("Expired link.", inner);
        Assert.Equal("Expired link.", customError.Message);
        Assert.Same(inner, customError.InnerException);
        Assert.Equal("Invalid signature.", new InvalidSignatureException(" ", inner).Message);
    }

    private static void VerifySettingsFallback(Secret oldKey, Secret newKey)
    {
        using var workspace = new TempWorkspace();
        var env = string.Join('\n',
        [
            "APP_ENV=testing",
            "APP_NAME=Larasharp",
            $"APP_KEY={newKey.Reveal()}",
            $"APP_PREVIOUS_KEYS={oldKey.Reveal()}",
            "DB_HOST=localhost",
            "DB_PORT=5432",
            "DB_DATABASE=larasharp",
            "DB_USERNAME=larasharp",
            "DB_PASSWORD=change-me",
            "QUEUE_CONNECTION=sync",
            "CACHE_STORE=array",
            "FILESYSTEM_DISK=local",
            "FILESYSTEM_URL=https://localhost/files/",
            "FILESYSTEM_KEY=change-me",
            "LOG_CHANNEL=null",
            "LOG_STACK=daily",
            "LOG_LEVEL=info",
            "LOG_DAILY_DAYS=14",
            "MAIL_MAILER=log",
            "RATE_LIMIT_PER_MINUTE=60",
            "OTEL_ENABLED=false",
            "OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4317",
        ]);
        var tempFile = workspace.WriteOwnerOnly("signed-url.env", env);

        var appOptions = SettingsStore.Load(tempFile);
        var fromAppOptions = new SignedUrlGenerator(new SignedUrlOptions(), applicationOptions: appOptions);
        var signedWithCurrent = fromAppOptions.Sign("https://example.com/fallback");
        Assert.True(fromAppOptions.HasValidSignature(signedWithCurrent));

        var signedWithOld = CreateGenerator(key: oldKey).Sign("https://example.com/fallback-old");
        Assert.True(fromAppOptions.HasValidSignature(signedWithOld));
    }
}
