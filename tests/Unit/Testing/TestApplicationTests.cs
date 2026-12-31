using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Context;
using Larasharp.Framework.Context.Contracts;
using Larasharp.Framework.Encryption.Contracts;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Hashing.Contracts;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Process.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Queue;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Xunit;
using FrameworkController = Larasharp.Framework.Http.Controllers.Controller;

namespace Larasharp.Tests.Unit.Testing;

public sealed class TestApplicationTests
{
    private static readonly string[] TagsAB = ["a", "b"];
    private static readonly string[] TagsA = ["a"];
    private static readonly string[] TagsAC = ["a", "c"];
    private static readonly string[] FlagsXY = ["x", "y"];
    private static readonly string[] RequiredErrors = ["required"];
    private static readonly string[] InvalidErrors = ["invalid"];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task FakeCacheExpiresWithApplicationTime()
    {
        await using var app = TestApplication.Create().Freeze(DateTimeOffset.UnixEpoch).FakeCache().Build();
        using var scope = app.Services.CreateScope();
        var cache = scope.ServiceProvider.GetRequiredService<CacheStore>();
        await cache.PutAsync("item", "value", TimeSpan.FromMinutes(5), TestContext.Current.CancellationToken);
        Assert.True(await cache.HasAsync("item", TestContext.Current.CancellationToken));
        app.Travel(TimeSpan.FromMinutes(6));
        Assert.False(await cache.HasAsync("item", TestContext.Current.CancellationToken));
        app.Cache.AssertPut("item");
    }

    [Fact]
    public async Task MissingHashProviderNamesTheTestRegistration()
    {
        await using var app = TestApplication.Create().Build();
        using var scope = app.Services.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IHashManager>();
        var error = Assert.Throws<InvalidOperationException>(() => manager.Driver("argon2id"));
        Assert.Contains("Argon2HashingServiceProvider", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DiApplicationSupportsClockEnvServicesAndCleansUpTempDir()
    {
        var frozenAt = new DateTimeOffset(2026, 6, 15, 10, 30, 0, TimeSpan.Zero);
        string rootPath;

        await using (var app = TestApplication.Create()
            .WithEnv("APP_NAME", "Acme \"Billing\" #1")
            .WithEnv("APP_DEBUG", "true")
            .WithEnv("EMPTY_SETTING", "")
            .Freeze(frozenAt)
            .Travel(TimeSpan.FromMinutes(15))
            .ConfigureServices(services => services.AddSingleton(new SampleDependency("wired")))
            .Build())
        {
            rootPath = app.RootPath;
            Assert.True(Directory.Exists(rootPath));
            Assert.True(app.Clock.IsFrozen);
            Assert.Equal(frozenAt.AddMinutes(15), app.Clock.Now());
            Assert.Equal(frozenAt.AddMinutes(15), app.Services.GetRequiredService<TimeProvider>().GetUtcNow());

            var hostEnv = app.Services.GetRequiredService<IHostEnvironment>();
            Assert.Equal("Testing", hostEnv.EnvironmentName);
            Assert.Equal("Acme \"Billing\" #1", hostEnv.ApplicationName);
            Assert.Equal(rootPath, hostEnv.ContentRootPath);
            Assert.NotNull(hostEnv.ContentRootFileProvider);

            app.Travel(TimeSpan.FromMinutes(5));
            Assert.Equal(frozenAt.AddMinutes(20), app.Clock.Now());
            app.Freeze(frozenAt);
            Assert.Equal(frozenAt, app.Clock.Now());

            var options = app.Services.GetRequiredService<SettingsStore>();
            Assert.Equal("Acme \"Billing\" #1", options.Get<AppOptions>().Name);
            Assert.True(options.Get<AppOptions>().Debug);
            Assert.Equal("Acme \"Billing\" #1", app.Services.GetRequiredService<IConfigRepository>().Get("APP_NAME"));
            Assert.Equal("Acme \"Billing\" #1", app.Services.GetRequiredService<IConfiguration>()["APP_NAME"]);
            Assert.Equal("wired", app.Services.GetRequiredService<SampleDependency>().Label);

            AssertDisabledAccessorsThrow(app);
            await app.DisposeAsync();
        }

        Assert.False(Directory.Exists(rootPath));
    }

    [Fact]
    public void SyncDisposeCleansUpDirectoryAndIsIdempotent()
    {
        var app = TestApplication.Create().Build();
        var rootPath = app.RootPath;
        Assert.True(Directory.Exists(rootPath));

        app.Dispose();
        app.Dispose();

        Assert.False(Directory.Exists(rootPath));
    }

    [Fact]
    public async Task AllFakesWireIntoDiAndExposeTypedProperties()
    {
        var registry = new JobRegistry();
        registry.Add(typeof(RecordJob));

        await using var app = TestApplication.Create()
            .FakeQueue(registry)
            .FakeMail()
            .FakeNotifications()
            .FakeEvents()
            .FakeBroadcast()
            .FakeCache()
            .FakeStorage()
            .FakeHttp(http => http.PreventStrayRequests().RespondJson(new { ok = true }))
            .FakeProcess(process => process.Fake("echo*", ProcessFake.Result("hello\n")))
            .Build();

        using var scope = app.Services.CreateScope();
        var services = scope.ServiceProvider;

        await services.GetRequiredService<QueueManager>().DispatchAsync(new RecordJob { Name = "j1" }, new DispatchOptions(), Token);
        app.Queue.AssertPushed<RecordJob>(job => job.Name == "j1");

        await services.GetRequiredService<IMailManager>().SendAsync(new Email("a@example.test", "Hi", "Body"), Token);
        app.Mail.AssertSentTo("a@example.test");

        var recipient = new Recipient("user-1") { Email = "u@example.test" };
        var delivery = new Delivery("sample.notice", Notification.Mail, recipient, "u@example.test", "Sub", "Body");
        await services.GetRequiredService<INotificationTransport>().SendAsync(delivery, Token);
        app.Notifications.AssertCount(1);

        await services.GetRequiredService<IEventDispatcher>().DispatchAsync(new SampleEvent("e1"), Token);
        app.Events.AssertDispatched<SampleEvent>(ev => ev.Id == "e1");

        await services.GetRequiredService<IBroadcaster>().BroadcastAsync(
            ["orders"], "order.created", new Dictionary<string, object?> { ["id"] = 7 }, cancellationToken: Token);
        Assert.Single(app.Broadcast.Recorded);

        await services.GetRequiredService<CacheStore>().PutAsync("k1", "v1", TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        app.Cache.AssertPut("k1", "v1");

        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes("stored")))
            await services.GetRequiredService<StorageDisk>().PutAsync("notes/a.txt", stream, Visibility.Private, Token);
        await app.Storage.AssertExistsAsync("notes/a.txt", "stored", Token);

        var httpResponse = await services.GetRequiredService<IHttpClient>().GetAsync("https://api.example.test/status", Token);
        Assert.True(httpResponse.Ok);
        app.Http.AssertSentCount(1);

        var processResult = await services.GetRequiredService<IProcessFactory>().RunAsync("echo hi", cancellationToken: Token);
        Assert.Equal("hello\n", processResult.Output);
        app.Process.AssertRan("echo*");

        app.Context.Add("tenant", "acme").AddHidden("token", "secret-val");
        app.Context.AssertHas("tenant", "acme").AssertHasHidden("token", "secret-val");

        await using var defaultFakes = TestApplication.Create().FakeHttp().FakeProcess().Build();
        var okRes = await defaultFakes.Services.GetRequiredService<IHttpClient>().GetAsync("https://default.example.test/ok", Token);
        Assert.True(okRes.Ok);
        var defaultProc = await defaultFakes.Services.GetRequiredService<IProcessFactory>().RunAsync("echo default", cancellationToken: Token);
        Assert.Equal(0, defaultProc.ExitCode);
    }

    [Fact]
    public async Task HttpApplicationRunsControllersRoutesMiddlewareAuthAndCleanup()
    {
        string rootPath;
        var app = await TestApplication.Create()
            .AddControllers(typeof(SampleTestController))
            .AddControllers(typeof(TestApplication).Assembly)
            .ConfigureHttp(http => http.BuildVersion = "test-1.0")
            .ConfigureMiddleware(pipeline => pipeline.Use(async (context, next) =>
            {
                context.Response.Headers["X-Test-Middleware"] = "active";
                await next(context).ConfigureAwait(false);
            }))
            .MapRoutes(routes => routes.MapGet("/v1/ping", () => Results.Ok(new { pong = true })))
            .FakeHttp(http => http.RespondJson(new { upstream = "ok" }))
            .BuildHttpAsync(Token);
        await using (app.ConfigureAwait(true))
        {
            rootPath = app.RootPath;
            Assert.True(Directory.Exists(rootPath));

            var controllerRes = await app.Client
                .ActingAs("alice", roles: ["admin"])
                .GetJsonAsync("/v1/sample/me", Token);
            controllerRes
                .AssertOk()
                .AssertHeader("X-Test-Middleware", "active")
                .AssertJsonPath("user", "alice")
                .AssertJsonPath("upstream", "ok");

            var guestClient = app.CreateClient();
            Assert.NotSame(app.Client, guestClient);
            var routeRes = await guestClient.GetJsonAsync("/v1/ping", Token);
            routeRes.AssertOk().AssertJsonPath("pong", true);
            app.Http.AssertSentCount(1);
        }

        Assert.False(Directory.Exists(rootPath));
    }

    [Fact]
    public async Task AssertJsonMissingValidationErrorsWithoutKeysFailsWhenErrorsArePresent()
    {
        var app = await TestApplication.Create()
            .MapRoutes(routes =>
            {
                routes.MapGet("/ok", () => Results.Ok(new { ok = true }));
                routes.MapGet("/empty-errors", () => Results.Ok(new { errors = new Dictionary<string, string[]>() }));
                routes.MapGet("/null-errors", () => Results.Ok(new { errors = (object?)null }));
                routes.MapGet("/empty-array-errors", () => Results.Ok(new { errors = Array.Empty<string>() }));
                routes.MapGet("/array-errors", () => Results.UnprocessableEntity(new { errors = InvalidErrors }));
                routes.MapGet("/scalar-errors", () => Results.UnprocessableEntity(new { errors = "invalid" }));
                routes.MapGet("/invalid", () => Results.UnprocessableEntity(new
                {
                    errors = new Dictionary<string, string[]> { ["email"] = RequiredErrors },
                }));
            })
            .BuildHttpAsync(Token);
        await using (app.ConfigureAwait(true))
        {
            (await app.Client.GetJsonAsync("/ok", Token))
                .AssertOk()
                .AssertJsonMissingValidationErrors();

            (await app.Client.GetJsonAsync("/empty-errors", Token))
                .AssertOk()
                .AssertJsonMissingValidationErrors();

            (await app.Client.GetJsonAsync("/null-errors", Token))
                .AssertOk()
                .AssertJsonMissingValidationErrors();

            (await app.Client.GetJsonAsync("/empty-array-errors", Token))
                .AssertOk()
                .AssertJsonMissingValidationErrors();

            var invalid = (await app.Client.GetJsonAsync("/invalid", Token)).AssertUnprocessable();
            invalid.AssertJsonMissingValidationErrors("name");
            Assert.Throws<TestAssertionException>(() => invalid.AssertJsonMissingValidationErrors());
            Assert.Throws<TestAssertionException>(() => invalid.AssertJsonMissingValidationErrors("email"));

            var arrayErrors = (await app.Client.GetJsonAsync("/array-errors", Token)).AssertUnprocessable();
            Assert.Throws<TestAssertionException>(() => arrayErrors.AssertJsonMissingValidationErrors());

            var scalarErrors = (await app.Client.GetJsonAsync("/scalar-errors", Token)).AssertUnprocessable();
            Assert.Throws<TestAssertionException>(() => scalarErrors.AssertJsonMissingValidationErrors());
        }
    }

    [Fact]
    public async Task HttpApplicationSupportsSyncDisposeAndCleansUpOnBuildFailure()
    {
        var app = await TestApplication.Create()
            .MapRoutes(routes => routes.MapGet("/healthz", () => Results.Ok(new { ok = true })))
            .BuildHttpAsync(Token);
        var rootPath = app.RootPath;
        (await app.Client.GetJsonAsync("/healthz", Token)).AssertOk();
        DisposeSync(app);
        Assert.False(Directory.Exists(rootPath));

        var controllerOnly = await TestApplication.Create()
            .AddControllers(typeof(SampleTestController))
            .FakeHttp(http => http.RespondJson(new { upstream = "direct" }))
            .BuildHttpAsync(Token);
        await using (controllerOnly.ConfigureAwait(true))
        {
            (await controllerOnly.Client.GetJsonAsync("/v1/sample/me", Token))
                .AssertOk()
                .AssertJsonPath("user", "guest")
                .AssertJsonPath("upstream", "direct");
        }

        Assert.Throws<InvalidDataException>(() => TestApplication.Create().WithEnv("APP_ENV", "invalid").Build());
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            TestApplication.Create().WithEnv("APP_ENV", "invalid").BuildHttpAsync(Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TestApplication.Create().ConfigureHttp(http => http.MaxRequestBodyBytes = 0).BuildHttpAsync(Token));
    }

    [Fact]
    public void BuilderGuardsInvalidArguments()
    {
        var builder = TestApplication.Create();
        Assert.Throws<ArgumentException>(() => builder.WithEnv(" ", "v"));
        Assert.Throws<ArgumentNullException>(() => builder.WithEnv("KEY", null!));
        Assert.Throws<ArgumentException>(() => builder.WithEnv("BAD=KEY", "v"));
        Assert.Throws<ArgumentException>(() => builder.WithEnv("BAD\nKEY", "v"));
        Assert.Throws<ArgumentException>(() => builder.WithEnv("KEY", "line1\nline2"));
        Assert.Throws<ArgumentNullException>(() => builder.ConfigureServices(null!));
        Assert.Throws<ArgumentNullException>(() => builder.ConfigureHttp(null!));
        Assert.Throws<ArgumentNullException>(() => builder.ConfigureMiddleware(null!));
        Assert.Throws<ArgumentNullException>(() => builder.MapRoutes(null!));
        Assert.Throws<ArgumentNullException>(() => builder.AddControllers((Type[])null!));
        Assert.Throws<ArgumentException>(() => builder.AddControllers(new Type[] { null! }));
        Assert.Throws<ArgumentNullException>(() => builder.AddControllers((Assembly[])null!));
        Assert.Throws<ArgumentException>(() => builder.AddControllers(new Assembly[] { null! }));
        Assert.Throws<ArgumentNullException>(() => builder.FakeEvents(null!));
    }

    [Fact]
    public async Task FakeHttpClientPreventsAllowsStrayRequestsAndAssertsOrder()
    {
        using var http = new FakeHttpClient();
        using var stubbed = new HttpResponseMessage(HttpStatusCode.Accepted);
        http
            .PreventStrayRequests()
            .AllowStrayRequests("https://allowed.example.test/*")
            .Respond("https://stubbed.example.test/*", stubbed);

        var strayError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            http.GetAsync("https://blocked.example.test/items", Token));
        Assert.Contains("GET", strayError.Message, StringComparison.Ordinal);
        Assert.Contains("https://blocked.example.test/items", strayError.Message, StringComparison.Ordinal);
        http.AssertNothingSent();

        var allowed = await http.GetAsync("https://allowed.example.test/health", Token);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);

        var matched = await http.PostAsync("https://stubbed.example.test/orders", new { id = 1 }, Token);
        Assert.Equal(HttpStatusCode.Accepted, matched.StatusCode);

        http.AssertSentInOrder(
            req => req.Method == HttpMethod.Get && req.Uri?.AbsolutePath == "/health",
            req => req.Method == HttpMethod.Post && req.Uri?.AbsolutePath == "/orders");

        var countError = Assert.Throws<InvalidOperationException>(() =>
            http.AssertSentInOrder(req => req.Method == HttpMethod.Get));
        Assert.Contains("Expected 1 HTTP request(s) in order, found 2.", countError.Message, StringComparison.Ordinal);

        var orderError = Assert.Throws<InvalidOperationException>(() =>
            http.AssertSentInOrder(
                req => req.Method == HttpMethod.Post,
                req => req.Method == HttpMethod.Get));
        Assert.Contains("index 0", orderError.Message, StringComparison.Ordinal);
        Assert.Contains("GET https://allowed.example.test/health", orderError.Message, StringComparison.Ordinal);

        http.AllowStrayRequests();
        var nowAllowed = await http.GetAsync("https://previously-blocked.example.test/ok", Token);
        Assert.Equal(HttpStatusCode.OK, nowAllowed.StatusCode);

        http.PreventStrayRequests(true).PreventStrayRequests(false);
        var stillAllowed = await http.GetAsync("https://still-allowed.example.test/ok", Token);
        Assert.Equal(HttpStatusCode.OK, stillAllowed.StatusCode);

        using var allowOnlyHttp = new FakeHttpClient();
        allowOnlyHttp.AllowStrayRequests("https://only-allowed.example.test/*");
        var allowedDirect = await allowOnlyHttp.GetAsync("https://only-allowed.example.test/ok", Token);
        Assert.Equal(HttpStatusCode.OK, allowedDirect.StatusCode);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            allowOnlyHttp.GetAsync("https://blocked-direct.example.test/fail", Token));

        Assert.Throws<ArgumentNullException>(() => http.AllowStrayRequests(null!));
        Assert.Throws<ArgumentException>(() => http.AllowStrayRequests(" "));
        Assert.Throws<ArgumentNullException>(() => http.AssertSentInOrder(null!));
        Assert.Throws<ArgumentException>(() => http.AssertSentInOrder([null!]));
    }

    [Fact]
    public void ContextAssertionsValidateVisibleHiddenEmptyExactAndRedactSecrets()
    {
        var context = new ContextRepository();
        context.AssertEmpty();
        context.AssertExact(new Dictionary<string, object?>());

        context
            .Add("tenant", "acme")
            .Add("count", 3)
            .Add("nullable", null)
            .Push("tags", "a", "b")
            .AddHidden("api_key", "super-secret-value")
            .AddHidden("flags", FlagsXY);

        context
            .AssertHas("tenant")
            .AssertHas("tenant", "acme")
            .AssertHas("count", 3)
            .AssertHas("nullable", null)
            .AssertHas("tags", TagsAB)
            .AssertMissing("absent")
            .AssertHasHidden("api_key")
            .AssertHasHidden("api_key", "super-secret-value")
            .AssertHasHidden("flags", FlagsXY)
            .AssertMissingHidden("absent_hidden")
            .AssertExact(new Dictionary<string, object?>
            {
                ["tenant"] = "acme",
                ["count"] = 3,
                ["nullable"] = null,
                ["tags"] = TagsAB,
            });

        var missingVisible = Assert.Throws<TestAssertionException>(() => context.AssertHas("nope"));
        Assert.Contains("Actual keys:", missingVisible.Message, StringComparison.Ordinal);
        Assert.Contains("tenant", missingVisible.Message, StringComparison.Ordinal);

        var wrongValue = Assert.Throws<TestAssertionException>(() => context.AssertHas("tenant", "other"));
        Assert.Contains("'other'", wrongValue.Message, StringComparison.Ordinal);
        Assert.Contains("'acme'", wrongValue.Message, StringComparison.Ordinal);

        Assert.Throws<TestAssertionException>(() => context.AssertHas("nullable", "not-null"));
        Assert.Throws<TestAssertionException>(() => context.AssertHas("tags", TagsA));
        Assert.Throws<TestAssertionException>(() => context.AssertHas("tags", TagsAC));
        Assert.Throws<TestAssertionException>(() => context.AssertHas("tenant", 42));

        var unexpectedVisible = Assert.Throws<TestAssertionException>(() => context.AssertMissing("tenant"));
        Assert.Contains("'acme'", unexpectedVisible.Message, StringComparison.Ordinal);

        var missingHidden = Assert.Throws<TestAssertionException>(() => context.AssertHasHidden("missing_secret"));
        Assert.Contains("api_key", missingHidden.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("super-secret-value", missingHidden.Message, StringComparison.Ordinal);

        var wrongHidden = Assert.Throws<TestAssertionException>(() => context.AssertHasHidden("api_key", "wrong-secret"));
        Assert.Contains("redacted", wrongHidden.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("super-secret-value", wrongHidden.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("wrong-secret", wrongHidden.Message, StringComparison.Ordinal);

        var presentHidden = Assert.Throws<TestAssertionException>(() => context.AssertMissingHidden("api_key"));
        Assert.Contains("redacted", presentHidden.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("super-secret-value", presentHidden.Message, StringComparison.Ordinal);

        var notEmptyBoth = Assert.Throws<TestAssertionException>(() => context.AssertEmpty());
        Assert.Contains("visible keys:", notEmptyBoth.Message, StringComparison.Ordinal);
        Assert.Contains("hidden keys (values redacted):", notEmptyBoth.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("super-secret-value", notEmptyBoth.Message, StringComparison.Ordinal);

        var exactDiff = Assert.Throws<TestAssertionException>(() => context.AssertExact(new Dictionary<string, object?>
        {
            ["tenant"] = "beta",
            ["required"] = 1,
        }));
        Assert.Contains("missing 'required'", exactDiff.Message, StringComparison.Ordinal);
        Assert.Contains("key 'tenant' expected 'beta', found 'acme'", exactDiff.Message, StringComparison.Ordinal);
        Assert.Contains("unexpected 'count'", exactDiff.Message, StringComparison.Ordinal);

        context.Forget("tenant", "count", "nullable", "tags");
        var notEmptyHiddenOnly = Assert.Throws<TestAssertionException>(() => context.AssertEmpty());
        Assert.DoesNotContain("visible keys:", notEmptyHiddenOnly.Message, StringComparison.Ordinal);
        Assert.Contains("hidden keys (values redacted): api_key, flags", notEmptyHiddenOnly.Message, StringComparison.Ordinal);

        context.Flush();
        context.Add("only", "visible");
        var notEmptyVisibleOnly = Assert.Throws<TestAssertionException>(() => context.AssertEmpty());
        Assert.Contains("visible keys: only", notEmptyVisibleOnly.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("hidden keys", notEmptyVisibleOnly.Message, StringComparison.Ordinal);

        IContextRepository nullContext = null!;
        Assert.Throws<ArgumentNullException>(() => nullContext.AssertHas("k"));
        Assert.Throws<ArgumentException>(() => context.AssertHas(" "));
        Assert.Throws<ArgumentNullException>(() => nullContext.AssertMissing("k"));
        Assert.Throws<ArgumentNullException>(() => nullContext.AssertHasHidden("k"));
        Assert.Throws<ArgumentNullException>(() => nullContext.AssertMissingHidden("k"));
        Assert.Throws<ArgumentNullException>(() => nullContext.AssertEmpty());
        Assert.Throws<ArgumentNullException>(() => nullContext.AssertExact(new Dictionary<string, object?>()));
        Assert.Throws<ArgumentNullException>(() => context.AssertExact(null!));
    }

    [Fact]
    public async Task TestApplicationProvidesCryptoAuthJsonPathAndBroadcastEventBridgeTypeMatching()
    {
        var app = await TestApplication.Create()
            .AddControllers(typeof(SampleTestController))
            .FakeHttp(http => http.RespondJson(new { upstream = "ok" }))
            .FakeBroadcast()
            .BuildHttpAsync(Token);
        await using var lifetime = app.ConfigureAwait(true);

        using (var scope = app.Services.CreateScope())
        {
            var encrypter = scope.ServiceProvider.GetRequiredService<IEncrypter>();
            Assert.Equal("hello", encrypter.DecryptString(encrypter.EncryptString("hello")));

            var hasher = scope.ServiceProvider.GetRequiredService<IHashManager>();
            var hashed = hasher.Make("secret");
            Assert.True(hasher.Check("secret", hashed));

            Assert.NotNull(scope.ServiceProvider.GetRequiredService<IAuthManager>());

            var events = scope.ServiceProvider.GetRequiredService<IEventDispatcher>();
            await events.DispatchAsync(new CustomNamedNowEvent("ord-1"), Token);
            await events.DispatchAsync(new CustomNamedQueuedEvent("ord-2"), Token);
        }

        app.Broadcast.AssertSent<CustomNamedNowEvent>();
        app.Broadcast.AssertSent<CustomNamedQueuedEvent>();
        app.Broadcast.AssertSent("custom.now");
        app.Broadcast.AssertSent("custom.queued");

        var json = await app.Client.ActingAs("user-7").GetJsonAsync("/v1/sample/me", Token);
        json.AssertOk();
        Assert.Equal("user-7", json.JsonPath("user"));
        Assert.Equal("ok", json.JsonPath<string>("upstream"));
        Assert.Null(json.JsonPath("missing"));

        var toon = await app.Client.ActingAs("user-7").GetToonAsync("/v1/sample/me", Token);
        toon.AssertOk();
        Assert.Equal("user-7", toon.ToonPath("user"));
        Assert.Equal("ok", toon.ToonPath<string>("upstream"));
        Assert.Null(toon.ToonPath("missing"));
    }

    private static void AssertDisabledAccessorsThrow(TestApplication app)
    {
        Action[] accessors =
        [
            () => _ = app.Client,
            () => _ = app.CreateClient(),
            () => _ = app.Queue,
            () => _ = app.Mail,
            () => _ = app.Notifications,
            () => _ = app.Events,
            () => _ = app.Broadcast,
            () => _ = app.Cache,
            () => _ = app.Storage,
            () => _ = app.Http,
            () => _ = app.Process,
        ];
        foreach (var accessor in accessors)
            Assert.Throws<InvalidOperationException>(accessor);
    }

    [Fact]
    public void DefaultTestEnvironmentUsesArrayNotificationTransport()
    {
        using var app = TestApplication.Create().Build();
        var transport = app.Services.GetRequiredService<Larasharp.Framework.Notifications.Contracts.INotificationTransport>();
        Assert.IsType<Larasharp.Framework.Notifications.Transports.ArrayTransport>(transport);
    }

    [Fact]
    public async Task AssertJsonStructureRejectsEmptyWhitespaceAndDotOnlyPaths()
    {
        var app = await TestApplication.Create()
            .MapRoutes(routes => routes.MapGet("/item", () => Results.Ok(new { id = 1 })))
            .BuildHttpAsync(Token);
        await using (app.ConfigureAwait(true))
        {
            var response = (await app.Client.GetJsonAsync("/item", Token)).AssertOk();
            response.AssertJsonStructure("id");
            Assert.Throws<ArgumentException>(() => response.AssertJsonStructure(""));
            Assert.Throws<ArgumentException>(() => response.AssertJsonStructure("   "));
            Assert.Throws<TestAssertionException>(() => response.AssertJsonStructure("..."));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DisposeAndDisposeAsyncStillCleanUpWhenHostedServiceStopThrows(bool disposeAsync)
    {
        var disposedCount = 0;
        var app = await TestApplication.Create()
            .ConfigureServices(services =>
            {
                services.AddSingleton(_ => new TrackingDisposable(() => disposedCount++));
                services.AddSingleton<IHostedService>(new ThrowingStopHostedService());
            })
            .BuildHttpAsync(Token);
        _ = app.Services.GetRequiredService<TrackingDisposable>();
        var root = app.RootPath;
        if (disposeAsync)
            await Assert.ThrowsAsync<InvalidOperationException>(() => app.DisposeAsync().AsTask());
        else
            Assert.Throws<InvalidOperationException>(() => DisposeSync(app));
        Assert.Equal(1, disposedCount);
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public async Task AssertJsonHandlesNumbersOutsideDecimalRange()
    {
        var app = await TestApplication.Create()
            .MapRoutes(routes => routes.MapGet("/big", () => Results.Ok(new
            {
                huge = 1e30,
                max = double.MaxValue,
            })))
            .BuildHttpAsync(Token);
        await using (app.ConfigureAwait(true))
        {
            var response = (await app.Client.GetJsonAsync("/big", Token)).AssertOk();
            response
                .AssertJsonPath("huge", 1e30)
                .AssertJsonPath("max", double.MaxValue)
                .AssertJson(new { huge = 1e30, max = double.MaxValue });
            Assert.Throws<TestAssertionException>(() => response.AssertJsonPath("huge", 2e30));
        }
    }

    [Fact]
    public async Task AssertJsonDoesNotUnderflowTinyNonZeroDoublesToZero()
    {
        var app = await TestApplication.Create()
            .MapRoutes(routes => routes.MapGet("/tiny", () => Results.Ok(new
            {
                epsilon = 1e-30,
            })))
            .BuildHttpAsync(Token);
        await using (app.ConfigureAwait(true))
        {
            var response = (await app.Client.GetJsonAsync("/tiny", Token)).AssertOk();
            response
                .AssertJsonPath("epsilon", 1e-30)
                .AssertJson(new { epsilon = 1e-30 });
            Assert.Throws<TestAssertionException>(() => response.AssertJsonPath("epsilon", 2e-30));
            Assert.Throws<TestAssertionException>(() => response.AssertJsonPath("epsilon", 0));
            Assert.Throws<TestAssertionException>(() => response.AssertJson(new { epsilon = 2e-30 }));
            Assert.Throws<TestAssertionException>(() => response.AssertJson(new { epsilon = 0 }));
        }
    }

    [Fact]
    public async Task EventFakeAssertListeningWorksBeforeEventDispatcherIsResolved()
    {
        await using var app = TestApplication.Create()
            .ConfigureServices(services =>
            {
                var registry = services.Last(item => item.ServiceType == typeof(JobRegistry)).ImplementationInstance as JobRegistry;
                Assert.NotNull(registry);
                registry.Add(typeof(SampleEventListener));
            })
            .FakeEvents()
            .Build();

        app.Events.AssertListening<SampleEvent, SampleEventListener>();
        Assert.Throws<InvalidOperationException>(() => app.Events.AssertListening<CustomNamedNowEvent, SampleEventListener>());
    }

    [Fact]
    public async Task BuildHttpAsyncStopsAndDisposesWebAppWhenPostStartFails()
    {
        var stopped = false;
        var disposedCount = 0;

        await Assert.ThrowsAsync<InvalidOperationException>(() => TestApplication.Create()
            .ConfigureServices(services =>
            {
                services.Configure<KestrelServerOptions>(kestrel =>
                {
                    kestrel.Listen(IPAddress.Loopback, 0);
                    kestrel.Listen(IPAddress.Loopback, 0);
                });
                services.AddSingleton(_ => new TrackingDisposable(() => disposedCount++));
                services.AddSingleton<IHostedService>(sp =>
                {
                    _ = sp.GetRequiredService<TrackingDisposable>();
                    return new TrackingStopHostedService(() => stopped = true);
                });
            })
            .BuildHttpAsync(Token));

        Assert.True(stopped);
        Assert.Equal(1, disposedCount);
    }

    private static void DisposeSync(TestApplication app) => app.Dispose();

    private sealed class TrackingStopHostedService(Action onStop) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken)
        {
            onStop();
            return Task.CompletedTask;
        }
    }

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Registered in JobRegistry for EventFake.AssertListening verification.")]
    private sealed class SampleEventListener : IListener<SampleEvent>
    {
        public Task HandleAsync(SampleEvent value, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class TrackingDisposable(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }

    private sealed class ThrowingStopHostedService : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("stop failed");
    }

    private sealed record SampleDependency(string Label);
    private sealed record SampleEvent(string Id);

    [BroadcastNow]
    private sealed record CustomNamedNowEvent(string Id) : IShouldBroadcast
    {
        public IReadOnlyList<Channel> BroadcastOn() => [new PrivateChannel($"orders.{Id}")];
        public string BroadcastAs() => "custom.now";
    }

    private sealed record CustomNamedQueuedEvent(string Id) : IShouldBroadcast
    {
        public IReadOnlyList<Channel> BroadcastOn() => [new PrivateChannel($"orders.{Id}")];
        public string BroadcastAs() => "custom.queued";
    }

    [Route("v1/sample")]
    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Activated by ASP.NET Core MVC controller routing.")]
    private sealed class SampleTestController(IHttpClient httpClient) : FrameworkController
    {
        [HttpGet("me")]
        public async Task<IActionResult> MeAsync(CancellationToken cancellationToken)
        {
            var upstream = await httpClient.GetAsync("https://upstream.example.test/check", cancellationToken).ConfigureAwait(false);
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "guest";
            return Ok(new
            {
                user = userId,
                upstream = upstream.JsonNode()?["upstream"]?.GetValue<string>() ?? "none",
            });
        }
    }
}
