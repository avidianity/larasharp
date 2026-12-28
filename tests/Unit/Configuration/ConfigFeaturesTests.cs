using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap.Console.Commands;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Console;
using Larasharp.Framework.Http.Middleware;
using Larasharp.Framework.Logging;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Bootstrap;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Http;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

public sealed class ConfigFeaturesTests
{
    [Fact]
    public async Task ConfigShowMasksConnectionsInDriverNamesAndRedisSettings()
    {
        var temp = RuntimeProcess.CreateWorkspace("driver settings ");
        try
        {
            EnvironmentFile.Initialize(temp.FullName);
            const string pasted = "localhost:6379,password=private,ssl=true";
            await File.AppendAllTextAsync(Path.Combine(temp.FullName, ".env"),
                $"\nCACHE_STORE={pasted}\nQUEUE_CONNECTION={pasted}\nREDIS_CONNECTION={pasted}\n", TestContext.Current.CancellationToken);
            var registry = CommandRegistry.Create(temp.FullName);
            RuntimeCommands.Register(registry, Application.Configure(), temp.FullName);
            foreach (var (section, key) in new[] { ("cache", "CACHE_STORE"), ("queue", "QUEUE_CONNECTION"), ("redis", "REDIS_CONNECTION") })
            {
                var (exit, text) = await RunCliAsync(registry, ["config:show", section]);
                Assert.Equal(0, exit);
                Assert.Contains($"{key}=***", text, StringComparison.Ordinal);
                Assert.DoesNotContain("private", text, StringComparison.Ordinal);
            }
        }
        finally
        {
            temp.Delete(true);
        }
    }

    [Fact]
    public void CustomLogLevelKeysPreserveMixedCaseAndRejectInvalidOrCollidingKeys()
    {
        using var fixture = new Fixture();
        File.AppendAllText(fixture.PathName, "\nLOG_MyChannel_LEVEL=error\n");
        var options = ApplicationOptions.Load(fixture.PathName);
        Assert.Equal(Severity.Error, options.Settings.Get<LogOptions>().LevelFor("mychannel"));
        Assert.Equal("error", options.Display["LOG_MyChannel_LEVEL"]);

        using var invalid = new Fixture();
        File.AppendAllText(invalid.PathName, "\nLOG_MyChannel_LEVEL=garbage\n");
        Assert.StartsWith("LOG_MyChannel_LEVEL must be one of:", Assert.Throws<InvalidDataException>(() =>
            ApplicationOptions.Load(invalid.PathName).Settings.Get<LogOptions>()).Message, StringComparison.Ordinal);

        using var colliding = new Fixture();
        File.AppendAllText(colliding.PathName, "\nLOG_AUDIT_LEVEL=warning\nLOG_audit_LEVEL=error\n");
        Assert.Throws<InvalidDataException>(() => ApplicationOptions.Load(colliding.PathName).Settings.Get<LogOptions>());
    }

    [Fact]
    public void AppOptionsParsesStandardSettingsAndExposesEnvironmentHelpers()
    {
        using var fixture = new Fixture();
        File.AppendAllText(fixture.PathName,
            "\nAPP_DEBUG=true\nAPP_URL=https://api.example.test\nAPP_TIMEZONE=UTC\nAPP_LOCALE=fr\nAPP_FALLBACK_LOCALE=en\n");
        var app = ApplicationOptions.Load(fixture.PathName).App;
        Assert.True(app.Debug);
        Assert.Equal("https://api.example.test/", app.Url?.AbsoluteUri);
        Assert.Equal("UTC", app.Timezone);
        Assert.Equal("fr", app.Locale);
        Assert.Equal("en", app.FallbackLocale);
        Assert.True(app.IsLocal);
        Assert.False(app.IsTesting);
        Assert.False(app.IsStaging);
        Assert.False(app.IsProduction);
        Assert.True(app.IsEnvironment("testing", "LOCAL"));
        Assert.False(app.IsEnvironment("staging", "production"));

        var staging = new AppOptions("Demo", "staging");
        Assert.True(staging.IsStaging);
        Assert.True(new AppOptions("Demo", "testing").IsTesting);
        Assert.True(new AppOptions("Demo", "production").IsProduction);

        using var badTz = new Fixture();
        File.AppendAllText(badTz.PathName, "\nAPP_TIMEZONE=Not/A_Real_Zone_12345\n");
        Assert.Equal("APP_TIMEZONE", Assert.Throws<InvalidDataException>(() => ApplicationOptions.Load(badTz.PathName)).Message);
    }

    [Fact]
    public void ConfigRepositoryEnforcesStrictTypesSupportsOverridesAndMasksSecrets()
    {
        using var fixture = new Fixture();
        File.AppendAllText(fixture.PathName,
            "\nCUSTOM_PORT=8080\nCUSTOM_RATE=0.75\nCUSTOM_FLAG=true\nCUSTOM_LIST=alpha, beta, gamma\nSTRIPE_SECRET=sk_live_123\nAPP_KEY=" + EnvEncryption.GenerateKey() + "\n");
        var options = ApplicationOptions.Load(fixture.PathName);
        var services = new ServiceCollection();
        new ConfigurationServiceProvider(options).Register(services);
        using var provider = services.BuildServiceProvider();
        var config = provider.GetRequiredService<IConfigRepository>();

        Assert.True(config.Has("app.name"));
        Assert.False(config.Has("missing.key"));
        Assert.Equal("Larasharp", config.String("app.name"));
        Assert.Equal("fallback", config.String("missing.key", "fallback"));
        Assert.Equal(8080, config.Integer("CUSTOM_PORT"));
        Assert.Equal(90, config.Integer("missing.int", 90));
        Assert.Equal(0.75, config.Float("CUSTOM_RATE"), 5);
        Assert.Equal(1.5, config.Float("missing.float", 1.5), 5);
        Assert.True(config.Boolean("CUSTOM_FLAG"));
        Assert.False(config.Boolean("missing.bool", false));
        Assert.Equal(["alpha", "beta", "gamma"], config.Array("CUSTOM_LIST"));
        Assert.Equal(["x"], config.Array("missing.list", ["x"]));
        Assert.Equal(Severity.Info, config.Enum<Severity>("LOG_LEVEL", Severity.Error));
        Assert.Equal(Severity.Warning, config.Enum<Severity>("missing.enum", Severity.Warning));
        Assert.Equal("sk_live_123", config.Secret("STRIPE_SECRET").Reveal());

        // Strict type checks reject silent coercion.
        config.Set([
            new KeyValuePair<string, object?>("num.val", 42),
            new KeyValuePair<string, object?>("dbl.val", 2.5d),
            new KeyValuePair<string, object?>("nan.dbl", double.NaN),
            new KeyValuePair<string, object?>("flt.val", 3.25f),
            new KeyValuePair<string, object?>("nan.flt", float.NaN),
            new KeyValuePair<string, object?>("dec.val", 4.5m),
            new KeyValuePair<string, object?>("lng.val", 10L),
            new KeyValuePair<string, object?>("bool.val", true),
            new KeyValuePair<string, object?>("bool.false", false),
            new KeyValuePair<string, object?>("bad.bool", "yes"),
            new KeyValuePair<string, object?>("list.val", new List<string> { "a", "b" }),
            new KeyValuePair<string, object?>("seq.val", Enumerable.Repeat("z", 1)),
            new KeyValuePair<string, object?>("sec.val", new Secret("hidden")),
            new KeyValuePair<string, object?>("bad.enum", "1"),
            new KeyValuePair<string, object?>("obj.val", new Uri("https://example.test")),
            new KeyValuePair<string, object?>("api.key", "k1"),
        ]);
        Assert.Equal("hidden", config.String("sec.val"));
        Assert.Equal("hidden", config.Secret("sec.val").Reveal());
        Assert.Equal(2.5, config.Float("dbl.val"), 5);
        Assert.Equal(3.25, config.Float("flt.val"), 5);
        Assert.Equal(4.5, config.Float("dec.val"), 5);
        Assert.Equal(10.0, config.Float("lng.val"), 5);
        Assert.Equal(42.0, config.Float("num.val"), 5);
        Assert.Equal(["a", "b"], config.Array("list.val"));
        Assert.Equal(["z"], config.Array("seq.val"));
        Assert.True(config.Boolean("bool.val"));
        Assert.False(config.Boolean("bool.false"));
        Assert.Equal(42, config.Get("num.val"));
        Assert.Equal("default", config.Get("absent", "default"));

        Assert.Throws<InvalidOperationException>(() => config.String("missing.key"));
        Assert.Throws<InvalidOperationException>(() => config.String("num.val"));
        Assert.Throws<InvalidOperationException>(() => config.Integer("missing.int"));
        Assert.Throws<InvalidOperationException>(() => config.Integer("app.name"));
        Assert.Throws<InvalidOperationException>(() => config.Float("missing.float"));
        Assert.Throws<InvalidOperationException>(() => config.Float("app.name"));
        Assert.Throws<InvalidOperationException>(() => config.Float("nan.dbl"));
        Assert.Throws<InvalidOperationException>(() => config.Float("nan.flt"));
        Assert.Throws<InvalidOperationException>(() => config.Boolean("missing.bool"));
        Assert.Throws<InvalidOperationException>(() => config.Boolean("num.val"));
        Assert.Throws<InvalidOperationException>(() => config.Boolean("bad.bool"));
        Assert.Throws<InvalidOperationException>(() => config.Array("missing.list"));
        Assert.Throws<InvalidOperationException>(() => config.Array("num.val"));
        Assert.Throws<InvalidOperationException>(() => config.Enum<Severity>("missing.enum"));
        Assert.Throws<InvalidOperationException>(() => config.Enum<Severity>("bad.enum"));
        Assert.Throws<InvalidOperationException>(() => config.Enum<Severity>("num.val"));
        Assert.Throws<InvalidOperationException>(() => config.Secret("num.val"));
        Assert.Throws<InvalidOperationException>(() => config.Secret("missing.secret"));

        // A login under a harmless key stays hidden too, even when a comma cuts it into two items.
        config.Set("search.host", "https://user:hunter2@search.test");
        config.Set("search.nodes", "https://user:hunt,er2@search.test".Split(','));
        Assert.Equal("***", config.Masked()["search.host"]);
        Assert.Equal("***", config.Masked()["search.nodes"]);

        // Removing a key with Set(key, null) works and Masked() redacts custom secrets.
        config.Set("num.val", null);
        Assert.False(config.Has("num.val"));
        var masked = config.Masked();
        Assert.Equal("***", masked["STRIPE_SECRET"]);
        Assert.Equal("***", masked["APP_KEY"]);
        Assert.Equal("***", masked["api.key"]);
        Assert.Equal("***", masked["sec.val"]);
        Assert.Equal("a,b", masked["list.val"]);
        Assert.Equal("false", masked["bool.false"]);
        Assert.Equal("Larasharp", masked["app.name"]);
        Assert.NotEmpty(config.All());

        var standalone = new ConfigRepository([new KeyValuePair<string, object?>("k", "v")]);
        Assert.Equal("v", standalone.String("k"));
        Assert.Empty(new ConfigRepository().All());
    }

    [Fact]
    public void EnvEncryptionRoundTripsProtectsTamperingAndEnforcesPermissions()
    {
        var key = EnvEncryption.GenerateKey();
        var cipher = EnvEncryption.Encrypt("APP_NAME=Larasharp\nDB_PASSWORD=secret\n", key);
        Assert.Equal("APP_NAME=Larasharp\nDB_PASSWORD=secret\n", EnvEncryption.Decrypt(cipher, key));

        var hexKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        Assert.Equal("hello", EnvEncryption.Decrypt(EnvEncryption.Encrypt("hello", hexKey), hexKey));
        var rawBase64Key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        Assert.Equal("hello", EnvEncryption.Decrypt(EnvEncryption.Encrypt("hello", rawBase64Key), rawBase64Key));

        // Wrong key, tampered payload, bad version, truncated payload, invalid base64, invalid key length all fail.
        Assert.ThrowsAny<CryptographicException>(() => EnvEncryption.Decrypt(cipher, EnvEncryption.GenerateKey()));
        var bytes = Convert.FromBase64String(cipher);
        bytes[^1] ^= 0xFF;
        Assert.ThrowsAny<CryptographicException>(() => EnvEncryption.Decrypt(Convert.ToBase64String(bytes), key));
        var badVersion = Convert.FromBase64String(cipher);
        badVersion[0] = 99;
        Assert.Throws<CryptographicException>(() => EnvEncryption.Decrypt(Convert.ToBase64String(badVersion), key));
        Assert.Throws<CryptographicException>(() => EnvEncryption.Decrypt("not-base64!", key));
        Assert.Throws<CryptographicException>(() => EnvEncryption.Decrypt(Convert.ToBase64String(new byte[4]), key));
        Assert.Throws<ArgumentException>(() => EnvEncryption.Encrypt("hi", "base64:" + Convert.ToBase64String(new byte[8])));
        Assert.Throws<ArgumentException>(() => EnvEncryption.Encrypt("hi", "not-valid-key!"));

        // File round-trip with prune, env-specific file, custom filename, and force guards.
        using var fixture = new Fixture();
        var root = Path.GetDirectoryName(fixture.PathName)!;
        var original = File.ReadAllText(fixture.PathName);
        var encrypted = EnvEncryption.EncryptFile(root, prune: true);
        Assert.True(encrypted.KeyGenerated);
        Assert.False(File.Exists(fixture.PathName));
        Assert.True(File.Exists(encrypted.TargetPath));

        var decryptedPath = EnvEncryption.DecryptFile(root, encrypted.Key);
        Assert.Equal(original, File.ReadAllText(decryptedPath));
        Assert.Equal(fixture.Config.App.Name, ApplicationOptions.Load(decryptedPath).App.Name);
        Assert.Throws<IOException>(() => EnvEncryption.EncryptFile(root, key: encrypted.Key, force: false));
        Assert.Throws<IOException>(() => EnvEncryption.DecryptFile(root, encrypted.Key, force: false));

        var overwritten = EnvEncryption.DecryptFile(root, encrypted.Key, force: true);
        Assert.Equal(original, File.ReadAllText(overwritten));
        var customPath = EnvEncryption.DecryptFile(root, encrypted.Key, filename: ".env.staging", force: true);
        var stagingEncrypted = EnvEncryption.EncryptFile(root, environment: "staging", key: encrypted.Key, force: true);
        Assert.False(stagingEncrypted.KeyGenerated);
        Assert.True(File.Exists(customPath));
        Assert.Throws<InvalidDataException>(() => EnvEncryption.EncryptFile(root, environment: "invalid"));
        Assert.Throws<ArgumentException>(() => EnvEncryption.DecryptFile(root, encrypted.Key, filename: "../escape"));
        Assert.Throws<ArgumentException>(() => EnvEncryption.DecryptFile(root, encrypted.Key, filename: "dir/file"));
        Assert.Throws<ArgumentException>(() => EnvEncryption.DecryptFile(root, encrypted.Key, filename: "dir\\file"));
        Assert.Throws<ArgumentException>(() => EnvEncryption.DecryptFile(root, encrypted.Key, filename: "C:.env"));
        Assert.Throws<ArgumentException>(() => EnvEncryption.DecryptFile(root, encrypted.Key, filename: "env:stream"));
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));

        // Payload version byte must be authenticated as GCM AAD (payload encrypted without AAD must fail).
        var rawKey = RandomNumberGenerator.GetBytes(32);
        var noAadEnvelope = new byte[1 + 12 + 16 + 5];
        noAadEnvelope[0] = 1;
        RandomNumberGenerator.Fill(noAadEnvelope.AsSpan(1, 12));
        using (var aes = new AesGcm(rawKey, 16))
        {
            aes.Encrypt(
                noAadEnvelope.AsSpan(1, 12),
                "hello"u8,
                noAadEnvelope.AsSpan(1 + 12 + 16),
                noAadEnvelope.AsSpan(1 + 12, 16));
        }
        Assert.ThrowsAny<CryptographicException>(() =>
            EnvEncryption.Decrypt(Convert.ToBase64String(noAadEnvelope), "base64:" + Convert.ToBase64String(rawKey)));
    }

    [Fact]
    public async Task MaintenanceModeBlocksRequestsHonorsExclusionsAndSupportsSecretBypass()
    {
        var temp = Directory.CreateTempSubdirectory("maintenance ");
        try
        {
            var token = TestContext.Current.CancellationToken;
            var mode = new FileMaintenanceMode(temp.FullName);
            Assert.False(await mode.IsActiveAsync(token));
            Assert.Null(await mode.CurrentAsync(token));
            await mode.DeactivateAsync(token);

            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => mode.ActivateAsync(new MaintenancePayload(Status: 200), token));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => mode.ActivateAsync(new MaintenancePayload(RetryAfterSeconds: 0), token));

            var setup = new ApplicationBuilderOptions
            {
                Services = services =>
                {
                    TestRoutes.Controllers(typeof(HealthController))(services);
                    services.AddSingleton<IMaintenanceMode>(mode);
                },
            };
            await using var app = TestApi.Create(setup);
            using var client = await app.StartClientAsync();

            using var live = await client.GetPathAsync("/health");
            Assert.Equal(HttpStatusCode.OK, live.StatusCode);

            var noSecretPayload = new MaintenancePayload();
            Assert.False(noSecretPayload.MatchesSecret("anything"));
            Assert.Null(noSecretPayload.CookieToken());
            Assert.False(noSecretPayload.MatchesCookie("anything"));
            Assert.False(noSecretPayload.IsExcluded("/health"));
            var relativePattern = new MaintenancePayload(Except: [" ", "status", "public/*"]);
            Assert.True(relativePattern.IsExcluded("/status"));
            Assert.True(relativePattern.IsExcluded("/public"));
            Assert.False(relativePattern.IsExcluded("/other"));

            // Minimal down file parses defaults cleanly; corrupt JSON falls back to default 503 without crashing.
            var downDir = Path.Combine(temp.FullName, "storage", "framework");
            var downPath = Path.Combine(downDir, "down");
            Directory.CreateDirectory(downDir);
            await File.WriteAllTextAsync(downPath, "{}", token);
            Assert.Equal(503, (await mode.CurrentAsync(token))!.Status);

            await File.WriteAllTextAsync(downPath, "{corrupt-json", token);
            Assert.Equal(503, (await mode.CurrentAsync(token))!.Status);

            await File.WriteAllTextAsync(downPath, "[]", token);
            Assert.Equal(503, (await mode.CurrentAsync(token))!.Status);

            await File.WriteAllTextAsync(downPath, """{"status":"bad","retry":-1}""", token);
            var fallbackPayload = (await mode.CurrentAsync(token))!;
            Assert.Equal(503, fallbackPayload.Status);
            Assert.Null(fallbackPayload.RetryAfterSeconds);
            await mode.DeactivateAsync(token);

            await mode.ActivateAsync(new MaintenancePayload(
                Status: StatusCodes.Status503ServiceUnavailable,
                RetryAfterSeconds: 120,
                Secret: "bypass-token-123",
                Except: ["/excluded", "/public/*"],
                Message: "Scheduled upgrade."), token);
            Assert.True(await mode.IsActiveAsync(token));
            FileProtection.Check(downPath);
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(downPath));
            var activePayload = (await mode.CurrentAsync(token))!;
            Assert.Equal("Scheduled upgrade.", activePayload.Message);
            Assert.False(activePayload.MatchesCookie(null));
            Assert.False(activePayload.MatchesSecret(null));

            // Regular endpoint returns 503 with Retry-After and message.
            using var blocked = await client.GetPathAsync("/health");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, blocked.StatusCode);
            Assert.Equal("120", blocked.Headers.GetValues("Retry-After").Single());
            var body = await TestApi.ReadAsync(blocked);
            Assert.Equal("Scheduled upgrade.", body["message"]!.GetValue<string>());

            // Excluded paths pass through (returns 404 from routing instead of 503).
            using var excluded = await client.GetPathAsync("/excluded");
            Assert.Equal(HttpStatusCode.NotFound, excluded.StatusCode);
            using var wildcardExcluded = await client.GetPathAsync("/public/ping");
            Assert.Equal(HttpStatusCode.NotFound, wildcardExcluded.StatusCode);

            // Header secret bypasses maintenance mode.
            using var headerReq = new HttpRequestMessage(HttpMethod.Get, "/health");
            headerReq.Headers.Add(MaintenanceModeMiddleware.SecretHeader, "bypass-token-123");
            using var headerRes = await client.SendAsync(headerReq, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, headerRes.StatusCode);

            // Secret path redirects and issues signed bypass cookie.
            using var noRedirectHandler = new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                CheckCertificateRevocationList = true,
            };
            using var rawClient = new HttpClient(noRedirectHandler) { BaseAddress = client.BaseAddress };
            using var secretHit = await rawClient.GetAsync(new Uri("/bypass-token-123", UriKind.Relative), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Redirect, secretHit.StatusCode);
            var setCookie = secretHit.Headers.GetValues("Set-Cookie").Single();
            Assert.Contains(MaintenanceModeMiddleware.BypassCookie + "=", setCookie, StringComparison.Ordinal);

            var cookiePair = setCookie.Split(';', 2)[0];
            using var cookieReq = new HttpRequestMessage(HttpMethod.Get, "/health");
            cookieReq.Headers.Add("Cookie", cookiePair);
            using var cookieRes = await rawClient.SendAsync(cookieReq, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, cookieRes.StatusCode);

            // Tampered cookie stays blocked.
            using var badCookieReq = new HttpRequestMessage(HttpMethod.Get, "/health");
            badCookieReq.Headers.Add("Cookie", MaintenanceModeMiddleware.BypassCookie + "=wrong");
            using var badCookieRes = await rawClient.SendAsync(badCookieReq, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, badCookieRes.StatusCode);

            await mode.DeactivateAsync(token);
            Assert.False(await mode.IsActiveAsync(token));
            using var restored = await client.GetPathAsync("/health");
            Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task CliCommandsSupportAboutFiltersConfigShowFilterEnvEncryptionAndMaintenance()
    {
        var temp = RuntimeProcess.CreateWorkspace("config cli ");
        try
        {
            EnvironmentFile.Initialize(temp.FullName);

            var registry = CommandRegistry.Create(temp.FullName);
            RuntimeCommands.Register(registry, Application.Configure(), temp.FullName);

            var (aboutExit, aboutText) = await RunCliAsync(registry, ["about", "--only=drivers", "--json"]);
            Assert.Equal(0, aboutExit);
            var aboutJson = JsonNode.Parse(aboutText)!.AsObject();
            Assert.False(aboutJson.ContainsKey("environment"));
            Assert.Equal("array", aboutJson["drivers"]!["cache"]!.GetValue<string>());
            Assert.Equal("null", aboutJson["drivers"]!["broadcasting"]!.GetValue<string>());
            Assert.Equal("null", aboutJson["drivers"]!["auth"]!.GetValue<string>());

            var envPath = Path.Combine(temp.FullName, ".env");
            await File.AppendAllTextAsync(envPath, "\nAUTH_GUARD=jwt\nJWT_ALGORITHM=HS256\nJWT_SECRET=super-secret-jwt-key-32-bytes-long!!\nJWT_ISSUER=acme\n", TestContext.Current.CancellationToken);
            var (jwtExit, jwtText) = await RunCliAsync(registry, ["config:show", "jwt"]);
            Assert.Equal(0, jwtExit);
            Assert.Contains("JWT_ALGORITHM=HS256", jwtText, StringComparison.Ordinal);
            Assert.Contains("JWT_SECRET=***", jwtText, StringComparison.Ordinal);
            Assert.DoesNotContain("super-secret-jwt-key", jwtText, StringComparison.Ordinal);
            var (authExit, authText) = await RunCliAsync(registry, ["config:show", "auth"]);
            Assert.Equal(0, authExit);
            Assert.Contains("AUTH_GUARD=jwt", authText, StringComparison.Ordinal);
            Assert.Contains("JWT_ISSUER=acme", authText, StringComparison.Ordinal);

            var (envAboutExit, envAboutText) = await RunCliAsync(registry, ["about", "--only=environment", "--json"]);
            Assert.Equal(0, envAboutExit);
            var envAboutJson = JsonNode.Parse(envAboutText)!.AsObject();
            Assert.True(envAboutJson.ContainsKey("environment"));
            Assert.False(envAboutJson.ContainsKey("drivers"));
            Assert.DoesNotContain("instance", envAboutText, StringComparison.Ordinal);

            await File.AppendAllTextAsync(envPath, "APP_INSTANCE=cell-a\n", TestContext.Current.CancellationToken);
            var (_, instanceText) = await RunCliAsync(registry, ["about", "--only=environment", "--json"]);
            Assert.Equal("cell-a", JsonNode.Parse(instanceText)!["environment"]!["instance"]!.GetValue<string>());

            Assert.Equal(0, (await RunCliAsync(registry, ["about", "--only=environment"])).Exit);
            Assert.Equal(0, (await RunCliAsync(registry, ["about", "--only=Environment"])).Exit);
            Assert.Equal(0, (await RunCliAsync(registry, ["about", "--only=DRIVERS"])).Exit);
            var (upperDriversExit, upperDriversText) = await RunCliAsync(registry, ["about", "--only=DRIVERS", "--json"]);
            Assert.Equal(0, upperDriversExit);
            var upperDriversJson = JsonNode.Parse(upperDriversText)!.AsObject();
            Assert.False(upperDriversJson.ContainsKey("environment"));
            Assert.True(upperDriversJson.ContainsKey("drivers"));
            Assert.Equal(1, (await RunCliAsync(registry, ["about", "--only=bogus"])).Exit);

            var (showExit, showText) = await RunCliAsync(registry, ["config:show", "mail"]);
            Assert.Equal(0, showExit);
            Assert.Contains("MAIL_MAILER=log", showText, StringComparison.Ordinal);
            Assert.DoesNotContain("CACHE_STORE=", showText, StringComparison.Ordinal);

            var (keyExit, keyText) = await RunCliAsync(registry, ["config:show", "APP_NAME"]);
            Assert.Equal(0, keyExit);
            Assert.Contains("APP_NAME=Larasharp", keyText, StringComparison.Ordinal);
            Assert.Equal(1, (await RunCliAsync(registry, ["config:show", "NO_SUCH_KEY"])).Exit);

            var (encExit, encText) = await RunCliAsync(registry, ["env:encrypt", "--prune"]);
            Assert.Equal(0, encExit);
            var keyLine = encText.Split('\n', StringSplitOptions.TrimEntries).Single(line => line.StartsWith("Key: ", StringComparison.Ordinal));
            var generatedKey = keyLine["Key: ".Length..];
            Assert.False(File.Exists(Path.Combine(temp.FullName, ".env")));

            Assert.Equal(1, (await RunCliAsync(registry, ["env:decrypt"])).Exit);
            Assert.Equal(1, (await RunCliAsync(registry, ["env:decrypt", "--key=" + EnvEncryption.GenerateKey()])).Exit);

            var (decExit, decText) = await RunCliAsync(registry, ["env:decrypt", "--key=" + generatedKey]);
            Assert.Equal(0, decExit);
            Assert.Contains("Decrypted: .env", decText, StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(temp.FullName, ".env")));

            var (reEncExit, reEncText) = await RunCliAsync(registry, ["env:encrypt", "--key=" + generatedKey, "--force"]);
            Assert.Equal(0, reEncExit);
            Assert.DoesNotContain("Key: ", reEncText, StringComparison.Ordinal);

            Assert.Equal(1, (await RunCliAsync(registry, ["down", "--retry=0"])).Exit);
            Assert.Equal(0, (await RunCliAsync(registry, ["down"])).Exit);

            var (downExit, downText) = await RunCliAsync(registry, ["down", "--secret=sec1", "--retry=60", "--status=503", "--message=Upgrading", "--except=/health"]);
            Assert.Equal(0, downExit);
            Assert.Contains("maintenance mode", downText, StringComparison.Ordinal);
            Assert.True(await new FileMaintenanceMode(temp.FullName).IsActiveAsync(TestContext.Current.CancellationToken));

            var (_, downAbout) = await RunCliAsync(registry, ["about"]);
            Assert.Contains("maintenance: down", downAbout, StringComparison.Ordinal);

            var (upExit, upText) = await RunCliAsync(registry, ["up"]);
            Assert.Equal(0, upExit);
            Assert.Contains("live", upText, StringComparison.Ordinal);
            Assert.False(await new FileMaintenanceMode(temp.FullName).IsActiveAsync(TestContext.Current.CancellationToken));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    private static async Task<(int Exit, string Output)> RunCliAsync(CommandRegistry registry, string[] args)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var exit = await registry.RunAsync(args, output, error).ConfigureAwait(false);
        return (exit, output.ToString());
    }
}
