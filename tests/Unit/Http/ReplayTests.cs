using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Http.Idempotency;
using Larasharp.Framework.Http.Middleware;
using Larasharp.Tests.Support.Http;
using Microsoft.Extensions.Options;
using System.Net;
using Xunit;

namespace Larasharp.Tests.Unit.Http;

public sealed class ReplayTests
{
    [Fact]
    public async Task InterruptedOwnerDoesNotAuthorizeASecondExecution()
    {
        await using var app = TestApi.Create();
        var store = app.Service<IdempotencyStore>();
        var token = TestApi.Cancellation;
        var owner = Assert.IsType<IdempotencyOwner>(await store.ClaimAsync("charge", "original", token));
        var context = new DefaultHttpContext();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            IdempotentResponse.RunAsync(context, _ => throw new OperationCanceledException(), store, owner));
        Assert.IsType<IdempotencyMismatch>(await store.ClaimAsync("charge", "new", token));
    }

    [Fact]
    public async Task ReplayedFailuresKeepRetryAfter()
    {
        await using var app = TestApi.Create();
        await CheckRetryAsync(app, app);
    }

    internal static async Task CheckRetryAsync(WebApplication first, WebApplication second)
    {
        using var left = await first.StartClientAsync().ConfigureAwait(false);
        using var right = ReferenceEquals(first, second) ? left : await second.StartClientAsync().ConfigureAwait(false);
        const string Path = "/v1/test-unavailable";
        using var original = await left.SendJsonAsync(HttpMethod.Post, Path, "{}", "failed").ConfigureAwait(false);
        using var replay = await right.SendJsonAsync(HttpMethod.Post, Path, "{}", "failed").ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, replay.StatusCode);
        Assert.True(replay.Headers.Contains(IdempotencyMiddleware.ReplayedHeader));
        Assert.Equal(TimeSpan.FromSeconds(120), replay.Headers.RetryAfter?.Delta);
        Assert.NotEqual(original.Headers.GetValues(RequestContext.RequestIdHeader).Single(),
            replay.Headers.GetValues(RequestContext.RequestIdHeader).Single());
    }

    [Fact]
    public async Task DuplicateTimeoutAndCancellationLeaveTheOwnerInControl()
    {
        await using var app = TestApi.Create();
        await CheckPendingAsync(app, app);
    }

    internal static async Task CheckPendingAsync(WebApplication first, WebApplication second)
    {
        var ownerStore = first.Service<IdempotencyStore>();
        var settings = Options.Create(new HttpOptions { IdempotencyWait = TimeSpan.FromMilliseconds(100) });
        var waiter = new IdempotencyStore(second.Service<TimeProvider>(), settings, second.Services.GetService<IIdempotencyClaimStore>());
        if (ReferenceEquals(first, second))
            ownerStore = waiter;

        var token = TestApi.Cancellation;
        var owner = Assert.IsType<IdempotencyOwner>(await ownerStore.ClaimAsync("pending", "body", token).ConfigureAwait(true));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        var waiting = waiter.ClaimAsync("pending", "body", cancel.Token);
        await cancel.CancelAsync().ConfigureAwait(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting).ConfigureAwait(true);

        var failure = await Assert.ThrowsAsync<HttpException>(() => waiter.ClaimAsync("pending", "body", token)).ConfigureAwait(true);
        Assert.Equal(503, failure.Status);
        Assert.Equal("1", failure.Headers["Retry-After"]);
        await ownerStore.CompleteAsync(owner, new StoredResponse(201, null, null, ReadOnlyMemory<byte>.Empty)).ConfigureAwait(true);
        var late = Assert.IsType<IdempotencyReplay>(await waiter.ClaimAsync("pending", "body", token).ConfigureAwait(true));
        Assert.Equal(201, late.Response.Status);
    }

    [Fact]
    public async Task NonHttpExceptionsCompleteIdempotentClaimsInsteadOfWedgingThem()
    {
        var setup = new Larasharp.Framework.Bootstrap.ApplicationBuilderOptions
        {
            Options = options => options.IdempotencyWait = TimeSpan.FromMilliseconds(100),
            Services = TestRoutes.Controllers(typeof(FailureController)),
        };
        await using var app = TestApi.Create(setup);
        using var client = await app.StartClientAsync();

        using var denied = await client.SendJsonAsync(HttpMethod.Post, "/v1/idempotent-denied", "{}", "denied-key");
        using var deniedReplay = await client.SendJsonAsync(HttpMethod.Post, "/v1/idempotent-denied", "{}", "denied-key");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, deniedReplay.StatusCode);
        Assert.True(deniedReplay.Headers.Contains(IdempotencyMiddleware.ReplayedHeader));
        Assert.NotEqual(denied.Headers.GetValues(RequestContext.RequestIdHeader).Single(),
            deniedReplay.Headers.GetValues(RequestContext.RequestIdHeader).Single());

        using var crashed = await client.SendJsonAsync(HttpMethod.Post, "/v1/idempotent-crash", "{}", "crash-key");
        using var crashedReplay = await client.SendJsonAsync(HttpMethod.Post, "/v1/idempotent-crash", "{}", "crash-key");
        Assert.Equal(HttpStatusCode.InternalServerError, crashed.StatusCode);
        Assert.Equal(HttpStatusCode.InternalServerError, crashedReplay.StatusCode);
        Assert.True(crashedReplay.Headers.Contains(IdempotencyMiddleware.ReplayedHeader));
    }

    [Fact]
    public async Task AbandonedClaimExpiresAfterLifetimeAndCanBeReclaimed()
    {
        var clock = new ManualTime();
        await using var app = TestApi.Create(Widgets.Setup(
            options => options.IdempotencyLifetime = TimeSpan.FromMinutes(5),
            services => services.AddSingleton<TimeProvider>(clock)));
        var store = app.Service<IdempotencyStore>();
        var token = TestApi.Cancellation;

        var owner = Assert.IsType<IdempotencyOwner>(await store.ClaimAsync("abandoned", "first", token));
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            IdempotentResponse.RunAsync(new DefaultHttpContext(), _ => throw new OperationCanceledException(), store, owner));
        Assert.IsType<IdempotencyMismatch>(await store.ClaimAsync("abandoned", "second", token));

        clock.Advance(TimeSpan.FromMinutes(5));
        var reclaimed = Assert.IsType<IdempotencyOwner>(await store.ClaimAsync("abandoned", "second", token));
        Assert.Equal("second", reclaimed.Fingerprint);
    }

    [Fact]
    public async Task IdempotencyWaitExpiresUsingInjectedTimeProvider()
    {
        var clock = new ManualTime();
        var store = new IdempotencyStore(clock, Options.Create(new HttpOptions { IdempotencyWait = TimeSpan.FromSeconds(30) }));
        var token = TestApi.Cancellation;

        _ = Assert.IsType<IdempotencyOwner>(await store.ClaimAsync("wait-key", "body", token));
        var waiting = store.ClaimAsync("wait-key", "body", token);
        Assert.False(waiting.IsCompleted);

        clock.Advance(TimeSpan.FromSeconds(30));
        var failure = await Assert.ThrowsAsync<HttpException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(2), token));
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, failure.Status);
        Assert.Equal("1", failure.Headers["Retry-After"]);
    }

    [Fact]
    public async Task PeriodicSweepEvictsExpiredIdempotencyEntries()
    {
        var clock = new ManualTime();
        var store = new IdempotencyStore(clock, Options.Create(new HttpOptions { IdempotencyLifetime = TimeSpan.FromMinutes(1) }));
        var token = TestApi.Cancellation;

        var first = Assert.IsType<IdempotencyOwner>(await store.ClaimAsync("first", "body", token));
        var second = Assert.IsType<IdempotencyOwner>(await store.ClaimAsync("second", "body", token));
        await store.CompleteAsync(first, new StoredResponse(200, null, null, ReadOnlyMemory<byte>.Empty));
        await store.CompleteAsync(second, new StoredResponse(200, null, null, ReadOnlyMemory<byte>.Empty));
        Assert.Equal(2, store.TrackedCount);

        clock.Advance(TimeSpan.FromMinutes(1));
        _ = Assert.IsType<IdempotencyOwner>(await store.ClaimAsync("third", "body", token));
        Assert.Equal(1, store.TrackedCount);
    }

    [Fact]
    public async Task PartialResponseWrittenBeforeExceptionIsClearedBeforeErrorRenderingAndReplay()
    {
        await using var app = TestApi.Create();
        var store = app.Service<IdempotencyStore>();
        var token = TestApi.Cancellation;
        var (_, firstBody) = await RunCapturedIdempotentErrorAsync(app, store, "partial-crash", "trace-first", null, async ctx =>
        {
            await ctx.Response.Body.WriteAsync("partial"u8.ToArray(), token).ConfigureAwait(false);
            throw new InvalidOperationException("mid-stream failure");
        }, token);
        await using (firstBody)
            await AssertServerErrorAsync(firstBody, "trace-first", token);

        var replayed = Assert.IsType<IdempotencyReplay>(await store.ClaimAsync("partial-crash", "body", token));
        using var replayBody = new MemoryStream();
        var replayContext = new DefaultHttpContext { TraceIdentifier = "trace-replay" };
        replayContext.Response.Body = replayBody;
        await IdempotentResponse.WriteAsync(replayContext, replayed.Response, replayed: true);
        Assert.True(replayContext.Response.Headers.ContainsKey(IdempotencyMiddleware.ReplayedHeader));
        await AssertServerErrorAsync(replayBody, "trace-replay", token);

        var nonReplayContext = new DefaultHttpContext { TraceIdentifier = "trace-direct" };
        nonReplayContext.Response.Body = new MemoryStream();
        await IdempotentResponse.WriteAsync(nonReplayContext, replayed.Response, replayed: false);
        Assert.False(nonReplayContext.Response.Headers.ContainsKey(IdempotencyMiddleware.ReplayedHeader));
    }

    [Fact]
    public async Task DifferentContentTypeWithSameBodyAndKeyIsRejectedAsMismatch()
    {
        await using var app = TestApi.Create();
        using var client = await app.StartClientAsync();

        using var first = await client.SendJsonAsync(HttpMethod.Post, "/v1/test-unavailable", "{}", "ct-key");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, first.StatusCode);

        using var secondRequest = new HttpRequestMessage(HttpMethod.Post, "/v1/test-unavailable")
        {
            Content = new StringContent("{}", System.Text.Encoding.UTF8, "text/plain"),
        };
        secondRequest.Headers.Add(IdempotencyMiddleware.Header, "ct-key");
        using var second = await client.SendAsync(secondRequest, TestApi.Cancellation);

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal(IdempotencyMiddleware.KeyReusedCode, (await TestApi.ReadAsync(second))["code"]?.GetValue<string>());
    }

    [Fact]
    public async Task UnsupportedMediaTypeReleasesIdempotencyClaim()
    {
        await using var app = TestApi.Create();
        using var client = await app.StartClientAsync();

        using var badRequest = new HttpRequestMessage(HttpMethod.Post, "/v1/test-charges")
        {
            Content = new StringContent("""{"amount":10}""", System.Text.Encoding.UTF8, "text/plain"),
        };
        badRequest.Headers.Add(IdempotencyMiddleware.Header, "ct-415");
        using var rejected = await client.SendAsync(badRequest, TestApi.Cancellation);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, rejected.StatusCode);

        using var retry = await client.SendJsonAsync(HttpMethod.Post, "/v1/test-charges", """{"amount":10}""", "ct-415");
        Assert.Equal(HttpStatusCode.BadGateway, retry.StatusCode);
        Assert.False(retry.Headers.Contains(IdempotencyMiddleware.ReplayedHeader));
    }

    [Fact]
    public async Task ExceptionPreservesOuterMiddlewareHeadersWhileClearingHandlerHeaders()
    {
        await using var app = TestApi.Create();
        var store = app.Service<IdempotencyStore>();
        var token = TestApi.Cancellation;
        var (context, body) = await RunCapturedIdempotentErrorAsync(
            app,
            store,
            "outer-headers",
            "trace-outer",
            ctx =>
            {
                ctx.Response.Headers["Access-Control-Allow-Origin"] = "https://example.com";
                ctx.Response.Headers["X-Outer-Keep"] = "original";
            },
            ctx =>
            {
                ctx.Response.Headers["Access-Control-Allow-Origin"] = "https://mutated.example";
                ctx.Response.Headers.Remove("X-Outer-Keep");
                ctx.Response.Headers["X-Handler-Temp"] = "leak";
                throw new InvalidOperationException("boom");
            },
            token);
        await using (body)
        {
            Assert.Equal("https://example.com", context.Response.Headers["Access-Control-Allow-Origin"].ToString());
            Assert.Equal("original", context.Response.Headers["X-Outer-Keep"].ToString());
            Assert.False(context.Response.Headers.ContainsKey("X-Handler-Temp"));
            await AssertServerErrorAsync(body, "trace-outer", token);
        }
    }

    [Fact]
    public async Task UnsupportedMediaTypeWithBodyForwardsResponseAndReleasesClaim()
    {
        await using var app = TestApi.Create();
        var store = app.Service<IdempotencyStore>();
        var token = TestApi.Cancellation;
        var owner = Assert.IsType<IdempotencyOwner>(await store.ClaimAsync("body-415", "first", token));
        using var body = new MemoryStream();
        var context = new DefaultHttpContext { RequestServices = app.Services };
        context.Response.Body = body;

        await IdempotentResponse.RunAsync(context, async ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
            await ctx.Response.Body.WriteAsync("""{"code":"unsupported_media_type"}"""u8.ToArray(), token).ConfigureAwait(false);
        }, store, owner);

        body.Position = 0;
        using var reader = new StreamReader(body);
        Assert.Equal("""{"code":"unsupported_media_type"}""", await reader.ReadToEndAsync(token));
        Assert.IsType<IdempotencyOwner>(await store.ClaimAsync("body-415", "second", token));
    }

    private static async Task<(DefaultHttpContext Context, MemoryStream Body)> RunCapturedIdempotentErrorAsync(
        WebApplication app,
        IdempotencyStore store,
        string key,
        string traceId,
        Action<HttpContext>? prepare,
        RequestDelegate next,
        CancellationToken token)
    {
        var owner = Assert.IsType<IdempotencyOwner>(await store.ClaimAsync(key, "body", token).ConfigureAwait(false));
        var body = new MemoryStream();
        var context = new DefaultHttpContext { RequestServices = app.Services, TraceIdentifier = traceId };
        context.Response.Body = body;
        prepare?.Invoke(context);
        await IdempotentResponse.RunAsync(context, next, store, owner).ConfigureAwait(false);
        return (context, body);
    }

    private static async Task AssertServerErrorAsync(MemoryStream body, string expectedTrace, CancellationToken token)
    {
        body.Position = 0;
        var json = (await System.Text.Json.Nodes.JsonNode.ParseAsync(body, cancellationToken: token).ConfigureAwait(false))!.AsObject();
        Assert.Equal("server_error", json["code"]?.GetValue<string>());
        Assert.Equal(expectedTrace, json["request_id"]?.GetValue<string>());
    }
}
