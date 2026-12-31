using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Client;
using Larasharp.Framework.Http.ContentNegotiation;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Http.Idempotency;
using Larasharp.Framework.Http.Middleware;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Configuration;
using Larasharp.Tests.Support.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Options;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using HttpJsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace Larasharp.Tests.Unit.Http;

public sealed class HttpAuditRegressionTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task IdempotencyReleasesMappedExceptionsStatus422And415AndReplaysPlainTextSafely()
    {
        var config = new ExceptionConfiguration();
        config.Map<InvalidOperationException, HttpException>(_ => HttpException.Validation(new Dictionary<string, string[]> { ["field"] = ["bad"] }));
        await using var app = TestApi.Create(new ApplicationBuilderOptions
        {
            Services = services => services.AddSingleton(config),
        });
        var store = app.Service<IdempotencyStore>();

        // Mapped 422 domain exception via IApplicationExceptionHandler releases claim instead of caching 24h.
        var ownerMapped = Assert.IsType<IdempotencyOwner>(await store.ClaimAsync("mapped-422", "fp", Token));
        var mappedCtx = new DefaultHttpContext { RequestServices = app.Services };
        mappedCtx.Response.Body = new MemoryStream();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            IdempotentResponse.RunAsync(mappedCtx, _ => throw new InvalidOperationException("domain denied"), store, ownerMapped));
        Assert.IsType<IdempotencyOwner>(await store.ClaimAsync("mapped-422", "fp-next", Token));

        // Direct 422 response status releases claim.
        var owner422 = Assert.IsType<IdempotencyOwner>(await store.ClaimAsync("status-422", "fp", Token));
        var ctx422 = new DefaultHttpContext { RequestServices = app.Services };
        ctx422.Response.Body = new MemoryStream();
        await IdempotentResponse.RunAsync(ctx422, ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
            return Task.CompletedTask;
        }, store, owner422);
        Assert.IsType<IdempotencyOwner>(await store.ClaimAsync("status-422", "fp-next", Token));

        // Thrown 415 HttpException releases claim.
        var owner415 = Assert.IsType<IdempotencyOwner>(await store.ClaimAsync("throw-415", "fp", Token));
        var ctx415 = new DefaultHttpContext { RequestServices = app.Services };
        ctx415.Response.Body = new MemoryStream();
        await Assert.ThrowsAsync<HttpException>(() =>
            IdempotentResponse.RunAsync(ctx415, _ => throw HttpException.FromStatus(StatusCodes.Status415UnsupportedMediaType), store, owner415));
        Assert.IsType<IdempotencyOwner>(await store.ClaimAsync("throw-415", "fp-next", Token));

        // Plain-text framework error replays cleanly without crashing on JsonNode.Parse.
        var plainStored = new StoredResponse(500, "text/plain; charset=utf-8", null, Encoding.UTF8.GetBytes("Plain server error"), FrameworkError: true);
        using var plainBody = new MemoryStream();
        var plainCtx = new DefaultHttpContext { TraceIdentifier = "trace-plain" };
        plainCtx.Response.Body = plainBody;
        await IdempotentResponse.WriteAsync(plainCtx, plainStored, replayed: true);
        Assert.Equal("Plain server error", Encoding.UTF8.GetString(plainBody.ToArray()));
        Assert.Equal("true", plainCtx.Response.Headers[IdempotencyMiddleware.ReplayedHeader].ToString());
    }

    [Fact]
    public async Task IdempotencyRenegotiatesBetweenToonAndJsonOnReplay()
    {
        var toonBytes = Encoding.UTF8.GetBytes("message: failed\ncode: bad_gateway\nrequest_id: trace-1");
        var storedToon = new StoredResponse(502, MediaTypes.ToonUtf8, null, toonBytes, FrameworkError: true);
        var (jsonCtx, jsonBytes) = await ReplayAsync(storedToon, MediaTypes.Json, "trace-json-replay");
        Assert.Equal(MediaTypes.JsonUtf8, jsonCtx.Response.ContentType);
        Assert.Contains("Accept", jsonCtx.Response.Headers.Vary.ToString(), StringComparison.OrdinalIgnoreCase);
        var parsedJson = JsonNode.Parse(jsonBytes)!.AsObject();
        Assert.Equal("bad_gateway", parsedJson["code"]?.GetValue<string>());
        Assert.Equal("trace-json-replay", parsedJson["request_id"]?.GetValue<string>());

        var storedJson = new StoredResponse(200, MediaTypes.JsonUtf8, null, "{\"name\":\"Bolt\"}"u8.ToArray(), FrameworkError: false);
        var (toonCtx, replayedToon) = await ReplayAsync(storedJson, MediaTypes.Toon, "trace-toon-replay");
        Assert.Equal(MediaTypes.ToonUtf8, toonCtx.Response.ContentType);
        Assert.Contains("Accept", toonCtx.Response.Headers.Vary.ToString(), StringComparison.OrdinalIgnoreCase);
        var decodedToon = ToonCodec.DecodeNode(Encoding.UTF8.GetString(replayedToon))!.AsObject();
        Assert.Equal("Bolt", decodedToon["name"]?.GetValue<string>());
    }

    private static async Task<(DefaultHttpContext Context, byte[] Body)> ReplayAsync(StoredResponse stored, string accept, string traceId)
    {
        using var output = new MemoryStream();
        var ctx = new DefaultHttpContext { TraceIdentifier = traceId };
        ctx.Request.Headers.Accept = accept;
        ctx.Response.Body = output;
        await IdempotentResponse.WriteAsync(ctx, stored, replayed: true).ConfigureAwait(false);
        return (ctx, output.ToArray());
    }

    [Fact]
    public async Task MemoryIdempotencyStoreBoundsEntriesAndBodyBytesAndMiddlewareBoundsRequestBody()
    {
        var clock = new ManualTime();
        var store = new MemoryIdempotencyClaimStore(clock, TimeSpan.FromMinutes(10), maxEntries: 2, maxTotalBodyBytes: 20);

        await CompleteEntryAsync(store, "k1", "fp1", 12);
        await CompleteEntryAsync(store, "k2", "fp2", 12);

        // Total body bytes (24 > 20) evicted oldest entry k1, leaving k2 (12 bytes).
        Assert.Equal(1, store.TrackedCount);
        Assert.Equal(12, store.TrackedBodyBytes);
        Assert.IsType<IdempotencyOwner>(await store.ClaimAsync("k1", "fp1-new", Token));

        // Claiming a 3rd key when maxEntries=2 evicts oldest settled entry k2.
        Assert.IsType<IdempotencyOwner>(await store.ClaimAsync("k3", "fp3", Token));
        Assert.Equal(2, store.TrackedCount);

        // IdempotencyMiddleware enforces bounded request body buffering (413 Payload Too Large).
        await using var app = TestApi.Create(Widgets.Setup(options => options.MaxRequestBodyBytes = 16));
        var ctx = new DefaultHttpContext { RequestServices = app.Services };
        ctx.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(new IdempotentAttribute()), "test"));
        ctx.Request.Method = HttpMethods.Post;
        ctx.Request.Headers[IdempotencyMiddleware.Header] = "bounded-key";
        ctx.Request.Body = new MemoryStream(new byte[64]);
        var error = await Assert.ThrowsAsync<HttpException>(() => IdempotencyMiddleware.InvokeAsync(ctx, _ => Task.CompletedTask));
        Assert.Equal(StatusCodes.Status413PayloadTooLarge, error.Status);
    }

    [Fact]
    public async Task MemoryIdempotencyStoreEvictsBatchHeadroomAndSkipsOversizedResponses()
    {
        var clock = new ManualTime();
        var batchStore = new MemoryIdempotencyClaimStore(clock, TimeSpan.FromMinutes(10), maxEntries: 16, maxTotalBodyBytes: 1024);
        for (var i = 0; i < 16; i++)
            await CompleteEntryAsync(batchStore, $"k{i}", $"fp{i}", 4);

        Assert.Equal(16, batchStore.TrackedCount);
        Assert.IsType<IdempotencyOwner>(await batchStore.ClaimAsync("k16", "fp16", Token));
        Assert.Equal(15, batchStore.TrackedCount);
        Assert.IsType<IdempotencyReplay>(await batchStore.ClaimAsync("k2", "fp2", Token));
        Assert.IsType<IdempotencyOwner>(await batchStore.ClaimAsync("k0", "fp0-new", Token));

        // Oversized response (> maxTotalBodyBytes) is not pinned in memory and does not evict existing entries.
        var capStore = new MemoryIdempotencyClaimStore(clock, TimeSpan.FromMinutes(10), maxEntries: 8, maxTotalBodyBytes: 20);
        await CompleteEntryAsync(capStore, "small", "fp-s", 10);
        await CompleteEntryAsync(capStore, "big", "fp-b", 25);

        Assert.Equal(10, capStore.TrackedBodyBytes);
        Assert.IsType<IdempotencyReplay>(await capStore.ClaimAsync("small", "fp-s", Token));
        Assert.IsType<IdempotencyMismatch>(await capStore.ClaimAsync("big", "fp-other", Token));
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.IsType<IdempotencyOwner>(await capStore.ClaimAsync("big", "fp-other", Token));
    }

    [Fact]
    public async Task IdempotentResponseStreamsOversizedBodiesWithoutBufferingUnboundedly()
    {
        await using var app = TestApi.Create(Widgets.Setup(options => options.MaxIdempotencyBodyBytes = 16));
        var store = app.Service<IdempotencyStore>();
        var payload = "0123456789abcdef-tail-exceeding-cap";
        var payloadBytes = Encoding.UTF8.GetBytes(payload);

        var streamed = await RunIdempotentBodyAsync(app, store, "stream-big", async (c, output) =>
        {
            await c.Response.Body.WriteAsync(payloadBytes.AsMemory(0, 10), Token).ConfigureAwait(false);
            await c.Response.Body.WriteAsync(ReadOnlyMemory<byte>.Empty, Token).ConfigureAwait(false);
            await c.Response.Body.FlushAsync(Token).ConfigureAwait(false);
            Assert.Equal(0, output.Length);
            await c.Response.Body.WriteAsync(payloadBytes.AsMemory(10), Token).ConfigureAwait(false);
            await c.Response.Body.FlushAsync(Token).ConfigureAwait(false);
        });
        Assert.Equal(payload, streamed);
        Assert.Equal(0, store.TrackedBodyBytes);
        Assert.IsType<IdempotencyMismatch>(await store.ClaimAsync("stream-big", "fp-other", Token));

        var released = await RunIdempotentBodyAsync(app, store, "stream-422", async (c, _) =>
        {
            c.Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
            await c.Response.Body.WriteAsync(payloadBytes, Token).ConfigureAwait(false);
        });
        Assert.Equal(payload, released);
        Assert.IsType<IdempotencyOwner>(await store.ClaimAsync("stream-422", "fp2", Token));

        using var crashOut = new MemoryStream();
        var crashOwner = Assert.IsType<IdempotencyOwner>(await store.ClaimAsync("stream-crash", "fp1", Token));
        var crashCtx = new DefaultHttpContext { RequestServices = app.Services };
        crashCtx.Response.Body = crashOut;
        await Assert.ThrowsAsync<InvalidOperationException>(() => IdempotentResponse.RunAsync(crashCtx, async c =>
        {
            await c.Response.Body.WriteAsync(payloadBytes, Token).ConfigureAwait(false);
            throw new InvalidOperationException("mid-stream boom");
        }, store, crashOwner));
        Assert.Equal(payload, Encoding.UTF8.GetString(crashOut.ToArray()));
        Assert.IsType<IdempotencyMismatch>(await store.ClaimAsync("stream-crash", "fp-other", Token));
    }

    [Fact]
    public async Task IdempotentResponseDoesNotAbandonClaimWhenFlushFailsAfterCompleteOrRelease()
    {
        var (claimStore, store) = CreateTrackedIdempotencyStore();

        var completeOwner = Assert.IsType<IdempotencyOwner>(await store.ClaimAsync("flush-after-complete", "fp1", Token));
        var completeCtx = new DefaultHttpContext();
        completeCtx.Response.Body = new FailingWriteStream();
        await Assert.ThrowsAsync<IOException>(() => IdempotentResponse.RunAsync(completeCtx, async ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status200OK;
            await ctx.Response.Body.WriteAsync("{\"ok\":true}"u8.ToArray(), Token).ConfigureAwait(false);
        }, store, completeOwner));
        Assert.Equal(1, claimStore.CompleteCount);
        Assert.Equal(0, claimStore.ReleaseCount);
        Assert.Equal(0, claimStore.AbandonCount);

        var releaseOwner = Assert.IsType<IdempotencyOwner>(await store.ClaimAsync("flush-after-release", "fp2", Token));
        var releaseCtx = new DefaultHttpContext();
        releaseCtx.Response.Body = new FailingWriteStream();
        await Assert.ThrowsAsync<IOException>(() => IdempotentResponse.RunAsync(releaseCtx, async ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
            await ctx.Response.Body.WriteAsync("{\"errors\":{}}"u8.ToArray(), Token).ConfigureAwait(false);
        }, store, releaseOwner));
        Assert.Equal(1, claimStore.CompleteCount);
        Assert.Equal(1, claimStore.ReleaseCount);
        Assert.Equal(0, claimStore.AbandonCount);
    }

    [Fact]
    public async Task IdempotentResponseRethrowsWithoutMutatingHeadersOrReleasingClaimWhenResponseHasStarted()
    {
        var (claimStore, store) = CreateTrackedIdempotencyStore();
        var owner = Assert.IsType<IdempotencyOwner>(await store.ClaimAsync("started-boom", "fp1", Token));

        var responseFeature = new StartedResponseFeature();
        var ctx = new DefaultHttpContext();
        ctx.Features.Set<IHttpResponseFeature>(responseFeature);
        ctx.Response.Body = new MemoryStream();

        var thrown = await Assert.ThrowsAsync<IOException>(() => IdempotentResponse.RunAsync(ctx, async c =>
        {
            c.Response.Headers["X-Custom"] = "sent";
            await c.Response.Body.WriteAsync("{\"partial\":true}"u8.ToArray(), Token).ConfigureAwait(false);
            responseFeature.MarkStarted();
            throw new IOException("downstream failure after headers sent");
        }, store, owner));

        Assert.Equal("downstream failure after headers sent", thrown.Message);
        Assert.Equal("sent", ctx.Response.Headers["X-Custom"].ToString());
        Assert.Equal(0, claimStore.ReleaseCount);
        Assert.Equal(0, claimStore.CompleteCount);
        Assert.Equal(1, claimStore.AbandonCount);
    }

    private static (TrackingClaimStore ClaimStore, IdempotencyStore Store) CreateTrackedIdempotencyStore()
    {
        var clock = new ManualTime();
        var claimStore = new TrackingClaimStore(new MemoryIdempotencyClaimStore(clock, TimeSpan.FromMinutes(10)));
        var store = new IdempotencyStore(clock, Options.Create(new HttpOptions()), claimStore);
        return (claimStore, store);
    }

    [Fact]
    public async Task NegotiationMiddlewareFallsBackToOriginalPayloadWhenBufferedJsonHasUtf8BomOrInvalidJson()
    {
        var middleware = new NegotiationMiddleware(Options.Create(new HttpOptions()));

        byte[] bomJson = [0xEF, 0xBB, 0xBF, .. "{\"ok\":true}"u8];
        var (bomCtx, bomBody) = await InvokeToonNegotiationAsync(middleware, HttpMethods.Get, MediaTypes.JsonUtf8, bomJson);
        Assert.Equal(StatusCodes.Status200OK, bomCtx.Response.StatusCode);
        Assert.Equal(MediaTypes.JsonUtf8, bomCtx.Response.ContentType);
        Assert.Equal(bomJson, bomBody);

        var rawBytes = "not-valid-json"u8.ToArray();
        var (invalidCtx, invalidBody) = await InvokeToonNegotiationAsync(middleware, HttpMethods.Get, MediaTypes.Json, rawBytes);
        Assert.Equal(StatusCodes.Status200OK, invalidCtx.Response.StatusCode);
        Assert.Equal(MediaTypes.Json, invalidCtx.Response.ContentType);
        Assert.Equal(rawBytes, invalidBody);

        var (headCtx, headBody) = await InvokeToonNegotiationAsync(middleware, HttpMethods.Head, MediaTypes.JsonUtf8, bomJson);
        Assert.Equal(StatusCodes.Status200OK, headCtx.Response.StatusCode);
        Assert.Equal(MediaTypes.JsonUtf8, headCtx.Response.ContentType);
        Assert.Empty(headBody);
    }

    private static async Task<(DefaultHttpContext Context, byte[] Body)> InvokeToonNegotiationAsync(
        NegotiationMiddleware middleware,
        string method,
        string contentType,
        byte[] payload)
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Method = method;
        ctx.Request.Headers.Accept = MediaTypes.Toon;
        using var output = new MemoryStream();
        ctx.Response.Body = output;
        await middleware.InvokeAsync(ctx, async c =>
        {
            c.Response.ContentType = contentType;
            await c.Response.Body.WriteAsync(payload, Token).ConfigureAwait(false);
        }).ConfigureAwait(false);
        return (ctx, output.ToArray());
    }

    private static async Task CompleteEntryAsync(MemoryIdempotencyClaimStore store, string key, string fingerprint, int bodyLength)
    {
        var owner = Assert.IsType<IdempotencyOwner>(await store.ClaimAsync(key, fingerprint, Token).ConfigureAwait(false));
        await store.CompleteAsync(owner, new StoredResponse(200, MediaTypes.JsonUtf8, null, new byte[bodyLength])).ConfigureAwait(false);
    }

    private static async Task<string> RunIdempotentBodyAsync(
        WebApplication app,
        IdempotencyStore store,
        string key,
        Func<HttpContext, MemoryStream, Task> action)
    {
        var owner = Assert.IsType<IdempotencyOwner>(await store.ClaimAsync(key, "fp1", Token).ConfigureAwait(false));
        using var output = new MemoryStream();
        var ctx = new DefaultHttpContext { RequestServices = app.Services };
        ctx.Response.Body = output;
        await IdempotentResponse.RunAsync(ctx, c => action(c, output), store, owner).ConfigureAwait(false);
        return Encoding.UTF8.GetString(output.ToArray());
    }

    [Fact]
    public async Task NegotiationMiddlewareBypassesNonJsonEnforcesCapEmitsVaryAndToonFormatterRejectsBadCharset()
    {
        var middleware = new NegotiationMiddleware(Options.Create(new HttpOptions { MaxNegotiationBufferBytes = 16 }));

        // 1. Non-JSON streaming response under Accept: text/toon writes directly to downstream without buffering.
        var streamCtx = new DefaultHttpContext();
        streamCtx.Request.Headers.Accept = MediaTypes.Toon;
        var directWrites = 0;
        var passthroughTarget = new ObservingStream(() => directWrites++);
        streamCtx.Response.Body = passthroughTarget;
        await middleware.InvokeAsync(streamCtx, async ctx =>
        {
            ctx.Response.ContentType = "text/event-stream";
            await ctx.Response.Body.WriteAsync("data: hello\n\n"u8.ToArray(), Token).ConfigureAwait(false);
            Assert.Equal(1, directWrites);
        });

        // 2. Oversized JSON response (> 16 bytes) spills buffered prefix + tail to passthrough JSON without OOMing.
        var bigJsonCtx = new DefaultHttpContext();
        bigJsonCtx.Request.Headers.Accept = MediaTypes.Toon;
        using var bigOut = new MemoryStream();
        bigJsonCtx.Response.Body = bigOut;
        var bigPayload = """{"message":"exceeds sixteen byte cap"}""";
        var bigBytes = Encoding.UTF8.GetBytes(bigPayload);
        await middleware.InvokeAsync(bigJsonCtx, async ctx =>
        {
            ctx.Response.ContentType = MediaTypes.JsonUtf8;
            await ctx.Response.Body.WriteAsync(bigBytes.AsMemory(0, 8), Token).ConfigureAwait(false);
            await ctx.Response.Body.WriteAsync(bigBytes.AsMemory(8), Token).ConfigureAwait(false);
            await ctx.Response.Body.WriteAsync(ReadOnlyMemory<byte>.Empty, Token).ConfigureAwait(false);
            await ctx.Response.Body.FlushAsync(Token).ConfigureAwait(false);
        });
        Assert.Equal(MediaTypes.JsonUtf8, bigJsonCtx.Response.ContentType);
        Assert.Equal(bigPayload, Encoding.UTF8.GetString(bigOut.ToArray()));

        var unconvertedCtx = new DefaultHttpContext();
        unconvertedCtx.Response.ContentType = MediaTypes.JsonUtf8;
        using (var unconvertedOut = new MemoryStream())
        {
            var unconvertedBuf = new NegotiationBufferStream(unconvertedOut, unconvertedCtx.Response, maxBytes: 32);
            await using var unconvertedLife = unconvertedBuf.ConfigureAwait(false);
            await unconvertedBuf.WriteAsync("{\"x\":1}"u8.ToArray(), Token);
            unconvertedCtx.Response.ContentType = "text/plain";
            await unconvertedBuf.FlushUnconvertedAsync(Token);
            Assert.Equal("{\"x\":1}", Encoding.UTF8.GetString(unconvertedOut.ToArray()));
        }

        // 3. Negotiated JSON ErrorBodyResult also emits Vary: Accept.
        var errorCtx = new DefaultHttpContext();
        errorCtx.Response.Body = new MemoryStream();
        var errorResult = new ErrorBodyResult(400, new ErrorBody("Bad", "bad_request", "req-1"), ResponseFormat.Json, plainText: false, new JsonSerializerOptions());
        await errorResult.ExecuteAsync(errorCtx);
        Assert.Contains("Accept", errorCtx.Response.Headers.Vary.ToString(), StringComparison.OrdinalIgnoreCase);

        // 4. ToonInputFormatter rejects unsupported charset (returns CanRead=false and throws 415 on direct ReadAsync).
        var formatter = new ToonInputFormatter(new JsonSerializerOptions());
        var badCharsetCtx = new DefaultHttpContext();
        badCharsetCtx.Request.ContentType = "text/toon; charset=utf-16";
        badCharsetCtx.Request.Body = new MemoryStream("name: Bolt"u8.ToArray());
        var metadata = new EmptyModelMetadataProvider().GetMetadataForType(typeof(string));
        var formatterContext = new InputFormatterContext(
            badCharsetCtx,
            string.Empty,
            new ModelStateDictionary(),
            metadata,
            (stream, encoding) => new StreamReader(stream, encoding));
        Assert.False(formatter.CanRead(formatterContext));
        var badReq = await Assert.ThrowsAsync<BadHttpRequestException>(() => formatter.ReadAsync(formatterContext));
        Assert.Equal(StatusCodes.Status415UnsupportedMediaType, badReq.StatusCode);
    }

    [Fact]
    public void NegotiationBufferStreamSynchronousWriteSpillAndUnsupportedOperationsBehaveCorrectly()
    {
        var syncCtx = new DefaultHttpContext();
        syncCtx.Response.ContentType = MediaTypes.JsonUtf8;
        using var syncOut = new MemoryStream();
        using var syncBuf = new NegotiationBufferStream(syncOut, syncCtx.Response, maxBytes: 10);

        Assert.False(syncBuf.CanRead);
        Assert.False(syncBuf.CanSeek);
        Assert.True(syncBuf.CanWrite);
        Assert.Equal(0, syncBuf.Length);
        Assert.Equal(0, syncBuf.Position);
        Assert.Throws<NotSupportedException>(() => syncBuf.Position = 1);
        Assert.Throws<NotSupportedException>(() => syncBuf.Read(new byte[1], 0, 1));
        Assert.Throws<NotSupportedException>(() => syncBuf.Seek(0, SeekOrigin.Begin));
        Assert.Throws<NotSupportedException>(() => syncBuf.SetLength(0));

        syncBuf.Write("{\"a\":"u8.ToArray(), 0, 5);
        syncBuf.Write(ReadOnlySpan<byte>.Empty);
        Assert.Equal(5, syncBuf.Length);
        Assert.Equal(5, syncBuf.Position);
        Assert.Equal("{\"a\":", Encoding.UTF8.GetString(syncBuf.ToArray()));
        syncBuf.Reset();
        Assert.Equal(0, syncBuf.Length);
        syncBuf.Write("{\"a\":"u8);
        syncBuf.Flush();
        Assert.Equal(0, syncOut.Length);

        syncBuf.Write("1234567890}"u8);
        Assert.Empty(syncBuf.ToArray());
        syncBuf.Write(" "u8);
        syncBuf.Flush();
        Assert.Equal("{\"a\":1234567890} ", Encoding.UTF8.GetString(syncOut.ToArray()));
    }

    [Fact]
    public async Task HttpClientIgnoresUnknownFieldsAllowsEmptyUrlHonorsRetryAfterDateOverridesContentTypeAndStreamsWithoutBuffering()
    {
        var clock = new ManualTime();
        using var fake = new FakeHttpClient(clock);

        // 1. Unknown extra JSON fields are ignored (both default options and DI LarasharpHttpClient).
        fake.RespondJson(new { display_name = "Bolt", extra_third_party_field = 123, nested_extra = new { a = 1 } });
        var withExtra = await fake.BaseUrl("https://api.example.test/v1").GetAsync("", Token);
        Assert.Equal("https://api.example.test/v1", fake.Recorded[0].Uri?.AbsoluteUri);
        Assert.Equal("Bolt", withExtra.Json<SimpleDto>()?.DisplayName);

        // Verify DI LarasharpHttpClient clones HttpJsonOptions with UnmappedMemberHandling.Skip.
        var httpJson = Options.Create(new HttpJsonOptions());
        Larasharp.Framework.Http.Bootstrap.HttpKernel.Json(httpJson.Value.SerializerOptions);
        using var stubHandler = new ExtraFieldsHandler();
        using var rawHttpClient = new HttpClient(stubHandler);
        var diClient = new LarasharpHttpClient(new SingleClientFactory(rawHttpClient), httpJson, clock);
        var diResponse = await diClient.BaseUrl("https://api.example.test/v1").GetAsync("", Token);
        Assert.Equal("Bolt", diResponse.Json<SimpleDto>()?.DisplayName);

        // 2. Retry-After (delta-seconds and HTTP-date) overrides explicit fixed Retry delay on 429/503.
        var httpDate = clock.GetUtcNow().AddSeconds(7).ToString("R");
        Assert.Equal(TimeSpan.FromSeconds(7), HttpRequestBuilder.ResolveRetryDelay(
            new HttpClientResponse(HttpStatusCode.TooManyRequests, ReadOnlyMemory<byte>.Empty, "", null,
                new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase) { ["Retry-After"] = [httpDate] }, null, null),
            TimeSpan.FromMilliseconds(50),
            clock));
        Assert.Equal(TimeSpan.FromSeconds(9), HttpRequestBuilder.ResolveRetryDelay(
            new HttpClientResponse(HttpStatusCode.ServiceUnavailable, ReadOnlyMemory<byte>.Empty, "", null,
                new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase) { ["Retry-After"] = ["9"] }, null, null),
            TimeSpan.FromMilliseconds(50),
            clock));
        var pastHttpDate = clock.GetUtcNow().AddSeconds(-5).ToString("R");
        Assert.Equal(TimeSpan.Zero, HttpRequestBuilder.ResolveRetryDelay(
            new HttpClientResponse(HttpStatusCode.TooManyRequests, ReadOnlyMemory<byte>.Empty, "", null,
                new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase) { ["Retry-After"] = [pastHttpDate] }, null, null),
            TimeSpan.FromMilliseconds(50),
            clock));
        await Assert.ThrowsAsync<ArgumentException>(() => fake.GetAsync("", Token));

        // 3. Content-Type header override works cleanly without FormatException/InvalidOperationException.
        fake.RespondText("patched");
        var overrideResponse = await fake
            .WithHeader("Content-Type", "application/merge-patch+json")
            .PatchAsync("https://api.example.test/items/1", new SimpleDto("Updated"), Token);
        Assert.True(overrideResponse.Ok);
        Assert.Equal("application/merge-patch+json", fake.Recorded[^1].ContentType);

        // 4. RetryTimes == 0 does not pre-buffer HttpContent streams into memory.
        using var trackingContent = new UnbufferedCheckContent("streamed-body");
        var preparedNoRetry = await HttpRequestBuilder.PrepareContentFactoryAsync(
            trackingContent, RequestBodyFormat.Json, null, null, HttpClientResponse.DefaultJsonOptions, bufferForRetry: false, Token);
        Assert.False(trackingContent.WasRead);
        Assert.Same(trackingContent, preparedNoRetry!());
    }

    [Fact]
    public async Task ErrorTranslationHandlesStructuredJsonExceptionsAndErrorRendererSurvivesReporterFailure()
    {
        CancellationToken observedToken = new CancellationToken(canceled: true);
        var config = new ExceptionConfiguration();
        config.Report<InvalidOperationException>((_, token) =>
        {
            observedToken = token;
            throw new InvalidOperationException("Reporter sink crashed.");
        });
        await using var app = TestApi.Create(new ApplicationBuilderOptions
        {
            Services = services => services.AddSingleton(config),
        });
        var messages = app.Service<MessageCatalog>();

        // Structured InnerException (FormatException) with Path maps to InvalidType regardless of message language.
        var localizedTypeError = new JsonException("Erreur de conversion locale", "$.birth_date", 0, 12, new FormatException("bad date"));
        var translated = ErrorTranslation.Json(localizedTypeError, messages);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, translated.Status);
        Assert.Equal(messages.Format(ErrorTranslation.InvalidTypeKey, ("PropertyName", "birth_date")), Assert.Single(translated.Errors["birth_date"]));

        // ErrorRenderer still writes HTTP error response even when ReportAsync throws.
        using var responseBody = new MemoryStream();
        var ctx = new DefaultHttpContext { RequestServices = app.Services, TraceIdentifier = "trace-survived" };
        ctx.Response.Body = responseBody;

        var renderer = app.Service<ErrorRenderer>();
        await renderer.WriteAsync(ctx, new InvalidOperationException("boom"));
        Assert.Equal(StatusCodes.Status500InternalServerError, ctx.Response.StatusCode);
        Assert.False(observedToken.IsCancellationRequested);
        var rendered = JsonNode.Parse(responseBody.ToArray())!.AsObject();
        Assert.Equal("trace-survived", rendered["request_id"]?.GetValue<string>());

        // ErrorRenderer still invokes ReportAsync with CancellationToken.None when RequestAborted is cancelled.
        observedToken = new CancellationToken(canceled: true);
        using var aborted = new CancellationTokenSource();
        await aborted.CancelAsync();
        using var abortedBody = new MemoryStream();
        var abortedCtx = new DefaultHttpContext { RequestServices = app.Services, TraceIdentifier = "trace-aborted", RequestAborted = aborted.Token };
        abortedCtx.Response.Body = abortedBody;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => renderer.WriteAsync(abortedCtx, new InvalidOperationException("boom")));
        Assert.False(observedToken.IsCancellationRequested);
    }

    [Fact]
    public async Task MaintenanceModeRestrictsBypassToGetHeadPreservesPathBaseAndSetsNoStoreOn503()
    {
        var mode = new StaticMaintenanceMode(new MaintenancePayload(
            Status: StatusCodes.Status503ServiceUnavailable,
            RetryAfterSeconds: 60,
            Secret: "secret-bypass",
            Except: [],
            Message: "Upgrading."));
        var middleware = new MaintenanceModeMiddleware();

        // POST to /secret-bypass does NOT bypass and throws 503 with Cache-Control: no-store.
        var postCtx = CreateMaintenanceContext(mode, HttpMethods.Post, "/app", "/secret-bypass");
        var postError = await Assert.ThrowsAsync<HttpException>(() => middleware.InvokeAsync(postCtx, _ => Task.CompletedTask));
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, postError.Status);
        Assert.Equal("no-store", postError.Headers["Cache-Control"]);

        // GET to /secret-bypass with PathBase="/app" sets cookie, Cache-Control: no-store, and redirects to "/app/".
        var getCtx = CreateMaintenanceContext(mode, HttpMethods.Get, "/app", "/secret-bypass");
        await middleware.InvokeAsync(getCtx, _ => Task.CompletedTask);
        Assert.Equal(StatusCodes.Status302Found, getCtx.Response.StatusCode);
        Assert.Equal("/app/", getCtx.Response.Headers.Location.ToString());
        Assert.Equal("no-store", getCtx.Response.Headers.CacheControl.ToString());

        // HEAD to /secret-bypass also redirects cleanly with PathBase preserved.
        var headCtx = CreateMaintenanceContext(mode, HttpMethods.Head, "/sub", "/secret-bypass");
        await middleware.InvokeAsync(headCtx, _ => Task.CompletedTask);
        Assert.Equal(StatusCodes.Status302Found, headCtx.Response.StatusCode);
        Assert.Equal("/sub/", headCtx.Response.Headers.Location.ToString());
    }

    private static DefaultHttpContext CreateMaintenanceContext(IMaintenanceMode mode, string method, string pathBase, string path)
    {
        var services = new ServiceCollection().AddSingleton(mode).BuildServiceProvider();
        var ctx = new DefaultHttpContext { RequestServices = services };
        ctx.Request.Method = method;
        ctx.Request.PathBase = pathBase;
        ctx.Request.Path = path;
        return ctx;
    }

    private sealed record SimpleDto(string DisplayName);

    private sealed class ObservingStream(Action onWrite) : Stream
    {
        private readonly MemoryStream inner = new();

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            onWrite();
            inner.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            onWrite();
            inner.Write(buffer);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            onWrite();
            return inner.WriteAsync(buffer, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                inner.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class SingleClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class ExtraFieldsHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"display_name":"Bolt","unknown_extra":999}""", Encoding.UTF8, MediaTypes.Json),
            });
    }

    private sealed class TrackingClaimStore(IIdempotencyClaimStore inner) : IIdempotencyClaimStore
    {
        public int CompleteCount { get; private set; }
        public int AbandonCount { get; private set; }
        public int ReleaseCount { get; private set; }

        public Task<IdempotencyClaim> ClaimAsync(string key, string fingerprint, CancellationToken cancellationToken = default) =>
            inner.ClaimAsync(key, fingerprint, cancellationToken);

        public Task CompleteAsync(IdempotencyOwner owner, StoredResponse response)
        {
            CompleteCount++;
            return inner.CompleteAsync(owner, response);
        }

        public Task AbandonAsync(IdempotencyOwner owner)
        {
            AbandonCount++;
            return inner.AbandonAsync(owner);
        }

        public Task ReleaseAsync(IdempotencyOwner owner)
        {
            ReleaseCount++;
            return inner.ReleaseAsync(owner);
        }
    }

    private sealed class FailingWriteStream : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count) => throw new IOException("Client disconnected.");

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException(new IOException("Client disconnected."));
    }

    private sealed class StartedResponseFeature : HttpResponseFeature
    {
        private bool started;

        public override bool HasStarted => started;

        public void MarkStarted()
        {
            started = true;
            if (Headers is HeaderDictionary dictionary)
                dictionary.IsReadOnly = true;
        }
    }

    private sealed class UnbufferedCheckContent(string text) : HttpContent
    {
        public bool WasRead { get; private set; }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            WasRead = true;
            var bytes = Encoding.UTF8.GetBytes(text);
            return stream.WriteAsync(bytes, 0, bytes.Length);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = Encoding.UTF8.GetByteCount(text);
            return true;
        }
    }
}
