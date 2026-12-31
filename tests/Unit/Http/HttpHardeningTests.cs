using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.ContentNegotiation;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Http.Idempotency;
using Larasharp.Framework.Http.Middleware;
using Larasharp.Framework.Http.RateLimiting;
using Larasharp.Framework.Http.Routing;
using Larasharp.Tests.Support.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Unit.Http;

public sealed class HttpHardeningTests
{
    [Fact]
    public void DefaultCallerUsesNameIdentifierOrSubAndNormalizesMappedIpv6()
    {
        var options = new HttpOptions();
        Assert.Null(options.ForwardedHeaders);

        var withNameId = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim(ClaimTypes.NameIdentifier, "primary-1"),
                new Claim("sub", "fallback-2"),
            ], "test")),
        };
        Assert.Equal("user:primary-1", options.Caller(withNameId));

        var withSubOnly = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "jwt-99")], "jwt")),
        };
        Assert.Equal("user:jwt-99", options.Caller(withSubOnly));

        var mapped = new DefaultHttpContext();
        mapped.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.10").MapToIPv6();
        Assert.Equal("anonymous:192.0.2.10", options.Caller(mapped));

        var nativeV6 = new DefaultHttpContext();
        nativeV6.Connection.RemoteIpAddress = IPAddress.Parse("2001:db8::1");
        Assert.Equal("anonymous:2001:db8::1", options.Caller(nativeV6));

        var missingIpA = new DefaultHttpContext();
        var missingIpB = new DefaultHttpContext();
        Assert.Equal("anonymous:unknown", options.Caller(missingIpA));
        Assert.Equal("anonymous:unknown", options.Caller(missingIpB));

        var bearerA = new DefaultHttpContext();
        bearerA.Connection.RemoteIpAddress = IPAddress.Loopback;
        bearerA.Request.Headers.Authorization = "Bearer secret-token-a";
        var bearerB = new DefaultHttpContext();
        bearerB.Connection.RemoteIpAddress = IPAddress.Loopback;
        bearerB.Request.Headers.Authorization = "Bearer secret-token-b";

        Assert.Equal("anonymous:127.0.0.1", options.Caller(bearerA));
        Assert.Equal("anonymous:127.0.0.1", options.Caller(bearerB));

        var blankAuth = new DefaultHttpContext();
        blankAuth.Connection.RemoteIpAddress = IPAddress.Loopback;
        blankAuth.Request.Headers.Authorization = "   ";
        Assert.Equal("anonymous:127.0.0.1", options.Caller(blankAuth));

        withNameId.Request.Headers.Authorization = "Bearer ignored-when-authenticated";
        Assert.Equal("user:primary-1", options.Caller(withNameId));
    }

    [Fact]
    public void HttpContextExtensionsExtractRequestMetadataAndValidateNulls()
    {
        Assert.Throws<ArgumentNullException>(() => ((HttpContext)null!).RequestId());
        Assert.Throws<ArgumentNullException>(() => ((HttpContext)null!).ClientIp());
        Assert.Throws<ArgumentNullException>(() => ((HttpContext)null!).BearerToken());
        Assert.Throws<ArgumentNullException>(() => ((HttpContext)null!).ExpectsJson());

        var context = new DefaultHttpContext { TraceIdentifier = "req-123" };
        Assert.Equal("req-123", context.RequestId());
        Assert.Null(context.ClientIp());

        context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.5").MapToIPv6();
        Assert.Equal("203.0.113.5", context.ClientIp());

        context.Connection.RemoteIpAddress = IPAddress.Parse("2001:db8::5");
        Assert.Equal("2001:db8::5", context.ClientIp());
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("Basic dXNlcjpwYXNz", null)]
    [InlineData("Bearer", null)]
    [InlineData("Bearer ", null)]
    [InlineData("Bearer    ", null)]
    [InlineData("BearerTokenNoSpace", null)]
    [InlineData("Bearer abc.def.ghi", "abc.def.ghi")]
    [InlineData("bearer   tok-1  ", "tok-1")]
    [InlineData("BEARER upper-tok", "upper-tok")]
    public void BearerTokenExtractsCaseInsensitiveTrimmedToken(string? header, string? expected)
    {
        var context = new DefaultHttpContext();
        if (header is not null)
        {
            context.Request.Headers.Authorization = header;
        }

        Assert.Equal(expected, context.BearerToken());
    }

    [Fact]
    public void BearerTokenHandlesMultipleAuthorizationHeaders()
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.Append("Authorization", "Basic ignored");
        context.Request.Headers.Append("Authorization", "Bearer second-token");
        Assert.Equal("second-token", context.BearerToken());
    }

    [Theory]
    [InlineData("application/json", null, true)]
    [InlineData("APPLICATION/JSON; charset=utf-8", null, true)]
    [InlineData("application/vnd.api+json", null, true)]
    [InlineData("application/json;q=0.5", null, true)]
    [InlineData("application/json;q=0", null, false)]
    [InlineData("application/vnd.api+json;q=0", null, false)]
    [InlineData("*/*", null, false)]
    [InlineData("text/html, */*;q=0.8", null, false)]
    [InlineData("text/html", "XMLHttpRequest", true)]
    [InlineData(null, "xmlhttprequest", true)]
    [InlineData("text/html", null, false)]
    [InlineData("text/plain", "Fetch", false)]
    [InlineData(null, null, false)]
    public void ExpectsJsonMatchesAcceptAndXRequestedWithSemantics(string? accept, string? requestedWith, bool expected)
    {
        var context = new DefaultHttpContext();
        if (accept is not null)
        {
            context.Request.Headers.Accept = accept;
        }

        if (requestedWith is not null)
        {
            context.Request.Headers["X-Requested-With"] = requestedWith;
        }

        Assert.Equal(expected, context.ExpectsJson());
    }

    [Fact]
    public async Task ResponsesAlwaysIncludeNoSniffSecurityHeader()
    {
        await using var app = CreateHardeningApp();
        using var client = await app.StartClientAsync();

        using var ok = await client.GetPathAsync("/v1/hardening/client-ip");
        using var missing = await client.GetPathAsync("/v1/hardening/missing");

        Assert.Equal("nosniff", ok.Headers.GetValues(RequestContext.ContentTypeOptionsHeader).Single());
        Assert.Equal("nosniff", missing.Headers.GetValues(RequestContext.ContentTypeOptionsHeader).Single());
    }

    [Fact]
    public async Task DisableThrottleSkipsStartupCheckAndRuntimeThrottling()
    {
        var classDisabled = new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new DisableThrottleAttribute(), new ThrottleAttribute("unknown")),
            "class-disabled");
        ThrottleMiddleware.Check(classDisabled, new HttpOptions());

        await using var app = CreateHardeningApp(options => options.RateLimits[HttpOptions.DefaultLimiter] = 1);
        using var client = await app.StartClientAsync();

        for (var i = 0; i < 4; i++)
        {
            using var response = await client.GetPathAsync("/v1/hardening/unthrottled");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.False(response.Headers.Contains(RequestLimiter.LimitHeader));
            Assert.False(response.Headers.Contains(RequestLimiter.RemainingHeader));
        }

        using var firstThrottled = await client.GetPathAsync("/v1/hardening/client-ip");
        using var secondThrottled = await client.GetPathAsync("/v1/hardening/client-ip");
        Assert.Equal(HttpStatusCode.OK, firstThrottled.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, secondThrottled.StatusCode);
    }

    [Fact]
    public async Task MemoryThrottleStoreRejectsNonPositiveWindow()
    {
        var store = new MemoryThrottleStore(new ManualTime());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            store.IncrementAsync("api", "caller", TimeSpan.Zero, TestApi.Cancellation).AsTask());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            store.IncrementAsync("api", "caller", TimeSpan.FromSeconds(-1), TestApi.Cancellation).AsTask());
        Assert.Throws<ArgumentOutOfRangeException>(() => new MemoryThrottleStore(new ManualTime(), maxEntries: 0));
    }

    [Fact]
    public async Task MemoryThrottleStoreEnforcesMaxEntriesAndEvictsOldest()
    {
        var clock = new ManualTime();
        var store = new MemoryThrottleStore(clock, maxEntries: 3);
        var window = TimeSpan.FromMinutes(1);

        Assert.Equal(1, (await store.IncrementAsync("api", "c1", window, TestApi.Cancellation)).Count);
        Assert.Equal(1, (await store.IncrementAsync("api", "c2", window, TestApi.Cancellation)).Count);
        Assert.Equal(1, (await store.IncrementAsync("api", "c3", window, TestApi.Cancellation)).Count);
        Assert.Equal(3, store.TrackedCount);

        // Touch c1 so c2 becomes the least recently accessed entry.
        Assert.Equal(2, (await store.IncrementAsync("api", "c1", window, TestApi.Cancellation)).Count);

        // Adding c4 must evict c2 and keep TrackedCount bounded at 3.
        Assert.Equal(1, (await store.IncrementAsync("api", "c4", window, TestApi.Cancellation)).Count);
        Assert.Equal(3, store.TrackedCount);
        Assert.Equal(3, (await store.IncrementAsync("api", "c1", window, TestApi.Cancellation)).Count);
        Assert.Equal(1, (await store.IncrementAsync("api", "c2", window, TestApi.Cancellation)).Count);
        Assert.Equal(3, store.TrackedCount);
    }

    [Fact]
    public async Task MemoryThrottleStoreEvictsBatchHeadroomAtCapacity()
    {
        var clock = new ManualTime();
        var store = new MemoryThrottleStore(clock, maxEntries: 16);
        var window = TimeSpan.FromMinutes(1);

        for (var i = 0; i < 16; i++)
            Assert.Equal(1, (await store.IncrementAsync("api", $"c{i}", window, TestApi.Cancellation)).Count);
        Assert.Equal(16, store.TrackedCount);

        // Adding the 17th entry evicts 12.5% (2 oldest: c0, c1) down to 14, then inserts c16 -> 15.
        Assert.Equal(1, (await store.IncrementAsync("api", "c16", window, TestApi.Cancellation)).Count);
        Assert.Equal(15, store.TrackedCount);

        // c2 is still tracked (count becomes 2), while c0 was evicted (re-inserting starts at 1).
        Assert.Equal(2, (await store.IncrementAsync("api", "c2", window, TestApi.Cancellation)).Count);
        Assert.Equal(1, (await store.IncrementAsync("api", "c0", window, TestApi.Cancellation)).Count);
        Assert.Equal(16, store.TrackedCount);
    }

    [Fact]
    public async Task ReportScopeDoubleDisposeDoesNotClobberLaterScope()
    {
        await using var app = CreateHardeningApp();
        IReadOnlyDictionary<string, object?>? captured = null;
        var channel = new CaptureReportSink(fields => captured = fields);
        var sink = new HttpErrorReportSink(
            app.Service<ErrorReporter>(),
            app.Service<ILogger<Larasharp.Framework.Foundation.ExceptionHandler>>(),
            channel);
        var firstContext = new DefaultHttpContext { TraceIdentifier = "req-1" };
        var secondContext = new DefaultHttpContext { TraceIdentifier = "req-2" };

        var firstScope = HttpErrorReportSink.BeginScope(firstContext, new HttpException("first", new InvalidOperationException("first")));
        firstScope.Dispose();

        using var secondScope = HttpErrorReportSink.BeginScope(secondContext, new HttpException("second", new InvalidOperationException("second")));
        firstScope.Dispose();

        await sink.ReportAsync(new InvalidOperationException("boom"), LogLevel.Error, new Dictionary<string, object?>(), TestApi.Cancellation);
        Assert.NotNull(captured);
        Assert.Equal("req-2", captured["requestId"]);
    }

    private sealed class CaptureReportSink(Action<IReadOnlyDictionary<string, object?>> onReport) : Larasharp.Framework.Foundation.Contracts.IExceptionReportSink
    {
        public Task ReportAsync(
            Exception exception,
            LogLevel level,
            IReadOnlyDictionary<string, object?> context,
            CancellationToken cancellationToken = default)
        {
            onReport(context);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task ReleasedRequestNoLongerCounts()
    {
        var clock = new ManualTime();
        var limiter = new RequestLimiter(clock);
        await limiter.ReleaseAsync("api", "caller", TestApi.Cancellation);
        Assert.Equal(1, await limiter.HitAsync("api", "caller", 2, TestApi.Cancellation));
        Assert.Equal(0, await limiter.HitAsync("api", "caller", 2, TestApi.Cancellation));
        await limiter.ReleaseAsync("api", "caller", TestApi.Cancellation);
        Assert.Equal(0, await limiter.HitAsync("api", "caller", 2, TestApi.Cancellation));
        clock.Advance(TimeSpan.FromMinutes(1));
        await limiter.ReleaseAsync("api", "caller", TestApi.Cancellation);
        Assert.Equal(1, await limiter.HitAsync("api", "caller", 2, TestApi.Cancellation));
    }

    [Fact]
    public async Task ThrottleMiddlewareThrowsClearlyWhenLimiterIsMissingAndClampsResetAt()
    {
        var clock = new ManualTime();
        var missingOptions = new HttpOptions();
        missingOptions.RateLimits.Remove(HttpOptions.DefaultLimiter);
        var missingMiddleware = new ThrottleMiddleware(Options.Create(missingOptions), new RequestLimiter(clock));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            missingMiddleware.InvokeAsync(new DefaultHttpContext(), _ => Task.CompletedTask));
        Assert.Contains("api", error.Message, StringComparison.Ordinal);

        var pastResetStore = new FixedResetStore(clock.GetUtcNow() - TimeSpan.FromSeconds(10));
        var clampedMiddleware = new ThrottleMiddleware(
            Options.Create(new HttpOptions { RateLimits = { [HttpOptions.DefaultLimiter] = 1 } }),
            new RequestLimiter(clock, pastResetStore));
        var refused = await Assert.ThrowsAsync<HttpException>(() =>
            clampedMiddleware.InvokeAsync(new DefaultHttpContext(), _ => Task.CompletedTask));
        var expectedMinReset = (clock.GetUtcNow().ToUnixTimeSeconds() + 1).ToString(CultureInfo.InvariantCulture);
        Assert.Equal(expectedMinReset, refused.Headers["X-RateLimit-Reset"]);

        var futureReset = clock.GetUtcNow() + TimeSpan.FromSeconds(45);
        var exactMiddleware = new ThrottleMiddleware(
            Options.Create(new HttpOptions { RateLimits = { [HttpOptions.DefaultLimiter] = 1 } }),
            new RequestLimiter(clock, new FixedResetStore(futureReset)));
        var refusedFuture = await Assert.ThrowsAsync<HttpException>(() =>
            exactMiddleware.InvokeAsync(new DefaultHttpContext(), _ => Task.CompletedTask));
        Assert.Equal(futureReset.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), refusedFuture.Headers["X-RateLimit-Reset"]);
    }

    [Theory]
    [InlineData("max_body_zero")]
    [InlineData("max_body_neg")]
    [InlineData("lifetime_zero")]
    [InlineData("wait_zero")]
    [InlineData("shutdown_zero")]
    [InlineData("error_window_neg")]
    [InlineData("version_header_blank")]
    [InlineData("caller_null")]
    public async Task PreflightRejectsInvalidHttpOptionsBounds(string scenario)
    {
        await using var app = CreateHardeningApp();
        var invalid = new HttpOptions();
        ApplyInvalidOption(invalid, scenario);
        var preflight = new Preflight(
            app.Service<MessageCatalog>(),
            app.Service<IServiceScopeFactory>(),
            app.Service<HealthCheckService>(),
            Options.Create(invalid),
            [])
        {
            Routes = app,
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            preflight.StartingAsync(TestApi.Cancellation));
    }

    [Fact]
    public void PreflightRequiredKeysIncludeNewHardeningKeys()
    {
        var keys = Preflight.RequiredKeys.ToHashSet(StringComparer.Ordinal);
        Assert.Contains(IdempotencyMiddleware.InvalidKey, keys);
        Assert.Contains("http.gateway_timeout", keys);
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("bad\u0007key")]
    [InlineData("bad\u007fkey")]
    [InlineData("bad\tkey")]
    public async Task IdempotencyRejectsWhitespaceAndControlCharacterKeys(string badKey)
    {
        await using var app = CreateHardeningApp();
        var context = new DefaultHttpContext { RequestServices = app.Services };
        context.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(new IdempotentAttribute()), "test"));
        context.Request.Headers[IdempotencyMiddleware.Header] = badKey;

        var error = await Assert.ThrowsAsync<HttpException>(() =>
            IdempotencyMiddleware.InvokeAsync(context, _ => Task.CompletedTask));
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, error.Status);
        Assert.Equal(
            app.Service<MessageCatalog>().Get(IdempotencyMiddleware.InvalidKey),
            Assert.Single(error.Errors[IdempotencyMiddleware.Field]));
    }

    [Fact]
    public async Task IdempotencyRejectsDuplicateHeadersHandlesEmptyAndEnforcesMaxLength()
    {
        await using var app = CreateHardeningApp();
        var duplicateContext = new DefaultHttpContext { RequestServices = app.Services };
        duplicateContext.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(new IdempotentAttribute()), "test"));
        duplicateContext.Request.Headers[IdempotencyMiddleware.Header] = new StringValues(["k1", "k2"]);
        var duplicateError = await Assert.ThrowsAsync<HttpException>(() =>
            IdempotencyMiddleware.InvokeAsync(duplicateContext, _ => Task.CompletedTask));
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, duplicateError.Status);
        Assert.Equal("The Idempotency-Key header is invalid.", Assert.Single(duplicateError.Errors[IdempotencyMiddleware.Field]));

        using var client = await app.StartClientAsync();

        using var emptyOptional = new HttpRequestMessage(HttpMethod.Post, "/v1/hardening/idempotent-empty");
        emptyOptional.Headers.TryAddWithoutValidation(IdempotencyMiddleware.Header, string.Empty);
        using var emptyOptionalResponse = await client.SendAsync(emptyOptional, TestApi.Cancellation);
        Assert.Equal(HttpStatusCode.NoContent, emptyOptionalResponse.StatusCode);

        using var emptyRequired = new HttpRequestMessage(HttpMethod.Post, "/v1/hardening/idempotent-required");
        emptyRequired.Headers.TryAddWithoutValidation(IdempotencyMiddleware.Header, string.Empty);
        using var emptyRequiredResponse = await client.SendAsync(emptyRequired, TestApi.Cancellation);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, emptyRequiredResponse.StatusCode);

        using var atLimit = await client.SendJsonAsync(
            HttpMethod.Post,
            "/v1/hardening/idempotent-required",
            "{}",
            new string('a', IdempotencyMiddleware.MaxKeyLength));
        Assert.Equal(HttpStatusCode.OK, atLimit.StatusCode);

        using var overLimit = await client.SendJsonAsync(
            HttpMethod.Post,
            "/v1/hardening/idempotent-required",
            "{}",
            new string('a', IdempotencyMiddleware.MaxKeyLength + 1));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, overLimit.StatusCode);
    }

    [Fact]
    public async Task IdempotentResponseReleasesAuthErrorsAndSkipsEmptyBodyWrites()
    {
        await using var app = CreateHardeningApp();
        using var client = await app.StartClientAsync();

        foreach (var path in new[] { "/v1/hardening/idempotent-unauth", "/v1/hardening/idempotent-status-401", "/v1/hardening/idempotent-status-403" })
        {
            var key = "auth-release-" + path;
            using var first = await client.SendJsonAsync(HttpMethod.Post, path, "{}", key);
            using var second = await client.SendJsonAsync(HttpMethod.Post, path, "{}", key);
            Assert.False(second.Headers.Contains(IdempotencyMiddleware.ReplayedHeader));
            Assert.Equal(first.StatusCode, second.StatusCode);
        }

        var store = app.Service<IdempotencyStore>();
        var token = TestApi.Cancellation;
        var owner = Assert.IsType<IdempotencyOwner>(await store.ClaimAsync("empty-204", "fp", token));
        var noWriteStream = new ThrowOnWriteStream();
        var firstContext = new DefaultHttpContext { RequestServices = app.Services };
        firstContext.Response.Body = noWriteStream;
        await IdempotentResponse.RunAsync(firstContext, ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status204NoContent;
            return Task.CompletedTask;
        }, store, owner);

        var replay = Assert.IsType<IdempotencyReplay>(await store.ClaimAsync("empty-204", "fp", token));
        var replayContext = new DefaultHttpContext();
        replayContext.Response.Body = noWriteStream;
        await IdempotentResponse.WriteAsync(replayContext, replay.Response, replayed: true);
        Assert.Equal(StatusCodes.Status204NoContent, replayContext.Response.StatusCode);
        Assert.True(replayContext.Response.Headers.ContainsKey(IdempotencyMiddleware.ReplayedHeader));

        await AssertStatusBodyForwardedAndReleasedAsync(app, store, StatusCodes.Status403Forbidden, "denied-body", token);
    }

    [Fact]
    public async Task IdempotencyBuffersAndReplaysFullDefaultBodyLimit()
    {
        await using var app = CreateHardeningApp();
        using var client = await app.StartClientAsync();
        var payload = "{\"note\":\"" + new string('x', 40 * 1024) + "\"}";

        using var first = await client.SendJsonAsync(HttpMethod.Post, "/v1/hardening/idempotent-required", payload, "large-body");
        using var second = await client.SendJsonAsync(HttpMethod.Post, "/v1/hardening/idempotent-required", payload, "large-body");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.True(second.Headers.Contains(IdempotencyMiddleware.ReplayedHeader));
    }

    [Fact]
    public async Task HttpExceptionFactoriesSupportGatewayTimeoutAndOptionalMessages()
    {
        Assert.Equal("gateway_timeout", ErrorCodes.GatewayTimeout);
        Assert.Equal("gateway_timeout", ErrorCodes.ForStatus(StatusCodes.Status504GatewayTimeout));

        Assert.Null(HttpException.BadRequest().UserMessage);
        Assert.Null(HttpException.BadRequest("   ").UserMessage);
        Assert.Equal("Bad input", HttpException.BadRequest("Bad input", "custom_bad").UserMessage);
        Assert.Equal("custom_bad", HttpException.BadRequest("Bad input", "custom_bad").Code);
        Assert.Equal("Login required", HttpException.Unauthenticated("Login required").UserMessage);
        Assert.Null(HttpException.Unauthenticated().UserMessage);
        Assert.Equal("No access", HttpException.Forbidden("No access").UserMessage);
        Assert.Equal("Missing item", HttpException.NotFound("Missing item").UserMessage);
        Assert.Equal("Already taken", HttpException.Conflict("dup", message: "Already taken").UserMessage);

        await using var app = CreateHardeningApp();
        using var client = await app.StartClientAsync();

        await AssertErrorResponseAsync(client, "/v1/hardening/gateway-timeout", HttpStatusCode.GatewayTimeout, "gateway_timeout", "Gateway Timeout");
        await AssertErrorResponseAsync(client, "/v1/hardening/bad-request", HttpStatusCode.BadRequest, "bad_cursor", "Invalid cursor range.");
    }

    [Fact]
    public async Task ErrorReporterCapsTrackedFingerprintsAndReportsOverflowConcurrently()
    {
        var clock = new ManualTime();
        using var logs = new LogCapture();
        await using var app = CreateHardeningApp(
            options => options.ErrorReportWindow = TimeSpan.FromMinutes(5),
            services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddSingleton<ILoggerProvider>(logs);
            });
        var reporter = app.Service<ErrorReporter>();
        var context = new DefaultHttpContext();

        reporter.Report(context, new HttpException("tracked-0", new InvalidOperationException("tracked-0")));
        Parallel.For(0, ErrorReporter.MaxTracked + 200, index =>
            reporter.Report(new DefaultHttpContext(), new HttpException($"err-{index}", new InvalidOperationException($"err-{index}"))));

        Assert.Equal(ErrorReporter.MaxTracked, reporter.TrackedCount);
        Assert.Equal(ErrorReporter.MaxTracked + 201, logs.Errors.Count());

        reporter.Report(context, new HttpException("tracked-0", new InvalidOperationException("tracked-0")));
        Assert.Equal(ErrorReporter.MaxTracked + 201, logs.Errors.Count());

        reporter.Report(context, new HttpException("overflow-again", new InvalidOperationException("overflow-again")));
        Assert.Equal(ErrorReporter.MaxTracked, reporter.TrackedCount);
        Assert.Equal(ErrorReporter.MaxTracked + 202, logs.Errors.Count());

        clock.Advance(TimeSpan.FromMinutes(5));
        reporter.Report(context, new HttpException("after-expiry", new InvalidOperationException("after-expiry")));
        Assert.Equal(1, reporter.TrackedCount);
    }

    [Fact]
    public async Task CanceledReadinessDoesNotReportDependencyFailure()
    {
        using var stop = new CancellationTokenSource();
        await using var app = CreateHardeningApp(services: services => services.AddHealthChecks()
            .AddCheck("database", () =>
            {
                stop.Cancel();
                return HealthCheckResult.Unhealthy("timeout");
            }));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ReadinessCheck.CheckAsync(
            app.Service<HealthCheckService>(), app.Service<IOptions<HttpOptions>>().Value, stop.Token));
    }

    [Fact]
    public async Task ReadinessCheckMapsHealthyDegradedAndUnhealthyEntries()
    {
        await using var app = CreateHardeningApp(services: services => services.AddHealthChecks()
            .AddCheck("db", () => HealthCheckResult.Healthy())
            .AddCheck("cache", () => HealthCheckResult.Degraded("slow"))
            .AddCheck("queue", () => HealthCheckResult.Unhealthy("down")));

        var (healthy, report) = await ReadinessCheck.CheckAsync(
            app.Service<HealthCheckService>(),
            app.Service<IOptions<HttpOptions>>().Value,
            TestApi.Cancellation);

        Assert.False(healthy);
        Assert.Equal("unavailable", report.Status);
        Assert.Equal("ok", report.Checks["db"]);
        Assert.Equal("degraded", report.Checks["cache"]);
        Assert.Equal("failed", report.Checks["queue"]);
    }

    [Fact]
    public async Task ForwardedHeadersAreOptInAndUpdateClientIpWhenConfigured()
    {
        await using var withoutForwarded = CreateHardeningApp();
        using var plainClient = await withoutForwarded.StartClientAsync();
        Assert.Equal("127.0.0.1", await ReadForwardedIpAsync(plainClient, "203.0.113.42"));

        await using var withForwarded = CreateHardeningApp(options => options.ForwardedHeaders = forwarded =>
        {
            forwarded.ForwardedHeaders = ForwardedHeaders.XForwardedFor;
            forwarded.KnownIPNetworks.Clear();
            forwarded.KnownProxies.Clear();
            forwarded.KnownProxies.Add(IPAddress.Loopback);
        });
        using var proxyClient = await withForwarded.StartClientAsync();
        Assert.Equal("203.0.113.42", await ReadForwardedIpAsync(proxyClient, "203.0.113.42"));
    }

    [Fact]
    public async Task ControllerHelpersExposeRequestMetadataAndAbortOverloads()
    {
        await using var app = CreateHardeningApp();
        using var client = await app.StartClientAsync();

        using var okRequest = new HttpRequestMessage(HttpMethod.Get, "/v1/hardening/controller-helpers");
        okRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "tok-abc");
        using var ok = await client.SendAsync(okRequest, TestApi.Cancellation);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var body = await TestApi.ReadAsync(ok);
        Assert.Equal(ok.Headers.GetValues(RequestContext.RequestIdHeader).Single(), body["request_id"]?.GetValue<string>());
        Assert.Equal("127.0.0.1", body["client_ip"]?.GetValue<string>());
        Assert.Equal("tok-abc", body["bearer_token"]?.GetValue<string>());

        await AssertErrorResponseAsync(client, "/v1/hardening/controller-helpers?mode=if-ex", HttpStatusCode.Conflict, "duplicate_item", "Duplicate item.");
        await AssertErrorResponseAsync(client, "/v1/hardening/controller-helpers?mode=if-status", HttpStatusCode.Gone, "bad_request", "Bad Request");
        await AssertErrorResponseAsync(client, "/v1/hardening/controller-helpers?mode=unless-ex", HttpStatusCode.Forbidden, "forbidden", "Denied by policy.");
        await AssertErrorResponseAsync(client, "/v1/hardening/controller-helpers?mode=unless-status", HttpStatusCode.NotFound, "not_found", "Not Found");
    }

    [Fact]
    public async Task IdempotentErrorReplayRewritesRequestIdForToonResponses()
    {
        await using var app = CreateHardeningApp();
        using var client = await app.StartClientAsync();

        using var first = await SendToonIdempotentAsync(client, "/v1/hardening/idempotent-bad-gateway", "toon-502-replay");
        using var second = await SendToonIdempotentAsync(client, "/v1/hardening/idempotent-bad-gateway", "toon-502-replay");

        Assert.Equal(HttpStatusCode.BadGateway, first.StatusCode);
        Assert.Equal(HttpStatusCode.BadGateway, second.StatusCode);
        Assert.Equal(MediaTypes.ToonUtf8, first.Content.Headers.ContentType?.ToString());
        Assert.Equal(MediaTypes.ToonUtf8, second.Content.Headers.ContentType?.ToString());
        Assert.Contains("Accept", first.Headers.Vary);
        Assert.False(first.Headers.Contains(IdempotencyMiddleware.ReplayedHeader));
        Assert.Equal("true", second.Headers.GetValues(IdempotencyMiddleware.ReplayedHeader).Single());

        var firstNode = ToonCodec.DecodeNode(await first.Content.ReadAsStringAsync(TestApi.Cancellation))!.AsObject();
        var secondNode = ToonCodec.DecodeNode(await second.Content.ReadAsStringAsync(TestApi.Cancellation))!.AsObject();
        Assert.Equal("bad_gateway", firstNode["code"]?.GetValue<string>());
        Assert.Equal("bad_gateway", secondNode["code"]?.GetValue<string>());
        Assert.Equal(first.Headers.GetValues(RequestContext.RequestIdHeader).Single(), firstNode["request_id"]?.GetValue<string>());
        Assert.Equal(second.Headers.GetValues(RequestContext.RequestIdHeader).Single(), secondNode["request_id"]?.GetValue<string>());
        Assert.NotEqual(firstNode["request_id"]?.GetValue<string>(), secondNode["request_id"]?.GetValue<string>());
    }

    private static async Task<HttpResponseMessage> SendToonIdempotentAsync(HttpClient client, string path, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent("{}", Encoding.UTF8, MediaTypes.Json),
        };
        request.Headers.TryAddWithoutValidation("Accept", MediaTypes.Toon);
        request.Headers.TryAddWithoutValidation(IdempotencyMiddleware.Header, key);
        return await client.SendAsync(request, TestApi.Cancellation).ConfigureAwait(false);
    }

    private static async Task AssertStatusBodyForwardedAndReleasedAsync(
        WebApplication app,
        IdempotencyStore store,
        int status,
        string payload,
        CancellationToken token)
    {
        var key = "status-" + status;
        var owner = Assert.IsType<IdempotencyOwner>(await store.ClaimAsync(key, "fp1", token).ConfigureAwait(false));
        using var forwarded = new MemoryStream();
        var context = new DefaultHttpContext { RequestServices = app.Services };
        context.Response.Body = forwarded;
        var bytes = System.Text.Encoding.UTF8.GetBytes(payload);
        await IdempotentResponse.RunAsync(context, ctx =>
        {
            ctx.Response.StatusCode = status;
            return ctx.Response.Body.WriteAsync(bytes, token).AsTask();
        }, store, owner).ConfigureAwait(false);

        Assert.Equal(payload, System.Text.Encoding.UTF8.GetString(forwarded.ToArray()));
        Assert.IsType<IdempotencyOwner>(await store.ClaimAsync(key, "fp2", token).ConfigureAwait(false));
    }

    private static async Task AssertErrorResponseAsync(
        HttpClient client,
        string path,
        HttpStatusCode expectedStatus,
        string expectedCode,
        string expectedMessage)
    {
        using var response = await client.GetPathAsync(path).ConfigureAwait(false);
        var body = await TestApi.ReadAsync(response).ConfigureAwait(false);
        Assert.Equal(expectedStatus, response.StatusCode);
        Assert.Equal((expectedCode, expectedMessage), (body["code"]?.GetValue<string>(), body["message"]?.GetValue<string>()));
    }

    private static async Task<string?> ReadForwardedIpAsync(HttpClient client, string forwardedFor)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/hardening/client-ip");
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        using var response = await client.SendAsync(request, TestApi.Cancellation).ConfigureAwait(false);
        return (await TestApi.ReadAsync(response).ConfigureAwait(false))["ip"]?.GetValue<string>();
    }

    private static WebApplication CreateHardeningApp(
        Action<HttpOptions>? options = null,
        Action<IServiceCollection>? services = null) =>
        TestApi.Create(new ApplicationBuilderOptions
        {
            Options = options,
            Services = collection =>
            {
                collection.AddTransient(_ => new HardeningController());
                TestRoutes.Controllers(typeof(HardeningController))(collection);
                services?.Invoke(collection);
            },
        });

    private static void ApplyInvalidOption(HttpOptions options, string scenario)
    {
        switch (scenario)
        {
            case "max_body_zero": options.MaxRequestBodyBytes = 0; break;
            case "max_body_neg": options.MaxRequestBodyBytes = -1; break;
            case "lifetime_zero": options.IdempotencyLifetime = TimeSpan.Zero; break;
            case "wait_zero": options.IdempotencyWait = TimeSpan.Zero; break;
            case "shutdown_zero": options.ShutdownTimeout = TimeSpan.Zero; break;
            case "error_window_neg": options.ErrorReportWindow = TimeSpan.FromSeconds(-1); break;
            case "version_header_blank": options.VersionHeader = "   "; break;
            case "caller_null": options.Caller = null!; break;
            default: throw new ArgumentOutOfRangeException(nameof(scenario));
        }
    }

    private sealed class FixedResetStore(DateTimeOffset resetAt) : IThrottleStore
    {
        public ValueTask<(long Count, DateTimeOffset ResetAt)> IncrementAsync(
            string limiter,
            string caller,
            TimeSpan window,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult((2L, resetAt));

        public ValueTask DecrementAsync(string limiter, string caller, CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;
    }

    private sealed class ThrowOnWriteStream : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => 0;
        public override long Position { get; set; }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new InvalidOperationException("Unexpected write.");
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Unexpected async write.");
    }
}
