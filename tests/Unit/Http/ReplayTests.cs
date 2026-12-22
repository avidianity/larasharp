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
        await ReplayChecks.CheckRetryAsync(app, app);
    }

    [Fact]
    public async Task DuplicateTimeoutAndCancellationLeaveTheOwnerInControl()
    {
        await using var app = TestApi.Create();
        await ReplayChecks.CheckPendingAsync(app, app);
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
        using var deniedRetry = await client.SendJsonAsync(HttpMethod.Post, "/v1/idempotent-denied", "{}", "denied-key");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, deniedRetry.StatusCode);
        Assert.False(deniedRetry.Headers.Contains(IdempotencyMiddleware.ReplayedHeader));
        Assert.NotEqual(denied.Headers.GetValues(RequestContext.RequestIdHeader).Single(),
            deniedRetry.Headers.GetValues(RequestContext.RequestIdHeader).Single());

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

    [Fact]
    public async Task DistinctAuthorizationHeadersFromSameIpDoNotReplayAndSameHeaderReplays()
    {
        await using var app = TestApi.Create();
        using var client = await app.StartClientAsync();

        using var firstA = await SendIdempotentWidgetAsync(client, "shared-auth-key", authorization: "Bearer token-alpha");
        using var firstB = await SendIdempotentWidgetAsync(client, "shared-auth-key", authorization: "Bearer token-beta");
        using var replayA = await SendIdempotentWidgetAsync(client, "shared-auth-key", authorization: "Bearer token-alpha");

        Assert.Equal(HttpStatusCode.Created, firstA.StatusCode);
        Assert.Equal(HttpStatusCode.Created, firstB.StatusCode);
        Assert.Equal(HttpStatusCode.Created, replayA.StatusCode);
        Assert.False(firstA.Headers.Contains(IdempotencyMiddleware.ReplayedHeader));
        Assert.False(firstB.Headers.Contains(IdempotencyMiddleware.ReplayedHeader));
        Assert.True(replayA.Headers.Contains(IdempotencyMiddleware.ReplayedHeader));

        var idA = (await TestApi.ReadAsync(firstA))["id"]!.GetValue<long>();
        var idB = (await TestApi.ReadAsync(firstB))["id"]!.GetValue<long>();
        var idReplayA = (await TestApi.ReadAsync(replayA))["id"]!.GetValue<long>();
        Assert.NotEqual(idA, idB);
        Assert.Equal(idA, idReplayA);
    }

    [Fact]
    public async Task DistinctCookieHeadersFromSameIpDoNotReplayAndSameCookieReplays()
    {
        await using var app = TestApi.Create();
        using var client = await app.StartClientAsync();

        using var firstA = await SendIdempotentWidgetAsync(client, "shared-cookie-key", cookie: "session=user-a");
        using var firstB = await SendIdempotentWidgetAsync(client, "shared-cookie-key", cookie: "session=user-b");
        using var replayA = await SendIdempotentWidgetAsync(client, "shared-cookie-key", cookie: "session=user-a");

        Assert.Equal(HttpStatusCode.Created, firstA.StatusCode);
        Assert.Equal(HttpStatusCode.Created, firstB.StatusCode);
        Assert.Equal(HttpStatusCode.Created, replayA.StatusCode);
        Assert.False(firstA.Headers.Contains(IdempotencyMiddleware.ReplayedHeader));
        Assert.False(firstB.Headers.Contains(IdempotencyMiddleware.ReplayedHeader));
        Assert.True(replayA.Headers.Contains(IdempotencyMiddleware.ReplayedHeader));

        var idA = (await TestApi.ReadAsync(firstA))["id"]!.GetValue<long>();
        var idB = (await TestApi.ReadAsync(firstB))["id"]!.GetValue<long>();
        var idReplayA = (await TestApi.ReadAsync(replayA))["id"]!.GetValue<long>();
        Assert.NotEqual(idA, idB);
        Assert.Equal(idA, idReplayA);
    }

    [Fact]
    public async Task AnonymousRequestsWithoutCredentialsKeepIpScopedReplay()
    {
        await using var app = TestApi.Create();
        using var client = await app.StartClientAsync();

        using var first = await SendIdempotentWidgetAsync(client, "anon-replay-key");
        using var replay = await SendIdempotentWidgetAsync(client, "anon-replay-key");

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.False(first.Headers.Contains(IdempotencyMiddleware.ReplayedHeader));
        Assert.True(replay.Headers.Contains(IdempotencyMiddleware.ReplayedHeader));
        Assert.Equal(
            (await TestApi.ReadAsync(first))["id"]!.GetValue<long>(),
            (await TestApi.ReadAsync(replay))["id"]!.GetValue<long>());
    }

    private static async Task<HttpResponseMessage> SendIdempotentWidgetAsync(
        HttpClient client,
        string key,
        string? authorization = null,
        string? cookie = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/test-widgets")
        {
            Content = new StringContent("""{"name":"Widget","quantity":1}""", System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Add(IdempotencyMiddleware.Header, key);
        if (authorization is not null)
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
        if (cookie is not null)
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
        return await client.SendAsync(request, TestApi.Cancellation).ConfigureAwait(false);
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
