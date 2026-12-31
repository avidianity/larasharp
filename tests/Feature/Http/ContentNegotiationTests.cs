using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Bootstrap;
using Larasharp.Framework.Http.ContentNegotiation;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Validation;
using Larasharp.Tests.Support.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Toon.Format;
using Xunit;

namespace Larasharp.Tests.Feature.Http;

public sealed class ContentNegotiationTests
{
    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

    [Theory]
    [InlineData(null, ResponseFormat.Json)]
    [InlineData("", ResponseFormat.Json)]
    [InlineData("*/*", ResponseFormat.Json)]
    [InlineData("text/*", ResponseFormat.Json)]
    [InlineData("application/json", ResponseFormat.Json)]
    [InlineData("text/toon", ResponseFormat.Toon)]
    [InlineData("application/toon", ResponseFormat.Toon)]
    [InlineData("text/toon;q=0.9, application/json;q=0.5", ResponseFormat.Toon)]
    [InlineData("application/json;q=0.9, text/toon;q=0.5", ResponseFormat.Json)]
    [InlineData("application/json, text/toon", ResponseFormat.Json)]
    [InlineData("text/toon, application/json", ResponseFormat.Json)]
    [InlineData("text/toon;q=0.5, */*", ResponseFormat.Toon)]
    [InlineData("text/toon;q=0", ResponseFormat.Json)]
    [InlineData("text/toon;q=0, */*;q=1", ResponseFormat.Json)]
    [InlineData("text/toon;q=0.5, application/json;q=0", ResponseFormat.Toon)]
    [InlineData("bad-header-token, text/toon", ResponseFormat.Toon)]
    [InlineData("bad-header-token", ResponseFormat.Json)]
    public void AcceptHeaderNegotiationFollowsQualityAndSpecificity(string? accept, ResponseFormat expected)
    {
        var context = new DefaultHttpContext();
        if (accept is not null)
        {
            context.Request.Headers.Accept = accept;
        }

        Assert.Equal(expected, MediaTypes.Negotiate(context.Request));
    }

    [Theory]
    [InlineData("text/toon", true, false)]
    [InlineData("text/toon; charset=utf-8", true, false)]
    [InlineData("APPLICATION/TOON; charset=UTF-8", true, false)]
    [InlineData("application/json", false, true)]
    [InlineData("application/problem+json; charset=utf-8", false, true)]
    [InlineData("application/octet-stream", false, false)]
    [InlineData(null, false, false)]
    public void MediaTypeHelpersMatchToonAndJsonParameters(string? contentType, bool isToon, bool isJson)
    {
        Assert.Equal(isToon, MediaTypes.IsToon(contentType));
        Assert.Equal(isJson, MediaTypes.IsJson(contentType));
    }

    [Theory]
    [InlineData("application/json", MediaTypes.JsonUtf8)]
    [InlineData("application/json;q=0.9, text/toon;q=0.5", MediaTypes.JsonUtf8)]
    [InlineData("text/toon;q=0", MediaTypes.JsonUtf8)]
    [InlineData("*/*", MediaTypes.JsonUtf8)]
    [InlineData("text/toon", MediaTypes.ToonUtf8)]
    [InlineData("application/toon", MediaTypes.ToonUtf8)]
    [InlineData("text/toon;q=0.9, application/json;q=0.5", MediaTypes.ToonUtf8)]
    [InlineData("text/toon;q=0.5, */*", MediaTypes.ToonUtf8)]
    public async Task ObjectResultAndTypedResultHonorAcceptNegotiation(string accept, string expectedContentType)
    {
        await using var app = CreateApp();
        using var api = await app.StartClientAsync();
        foreach (var path in new[] { "/v1/negotiation/object", "/v1/negotiation/typed" })
        {
            using var response = await SendAsync(api, HttpMethod.Get, path, accept);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(expectedContentType, response.Content.Headers.ContentType?.ToString());
            var text = await response.Content.ReadAsStringAsync(TestApi.Cancellation);
            var payload = expectedContentType == MediaTypes.ToonUtf8
                ? ToonCodec.Decode<NegotiationProbeController.SamplePayload>(text, JsonOptions)
                : JsonSerializer.Deserialize<NegotiationProbeController.SamplePayload>(text, JsonOptions);
            Assert.Equal("alpha", payload?.DisplayName);
            Assert.Equal(NegotiationProbeController.SampleKind.HighPriority, payload?.Kind);
            Assert.Equal(["x", "y"], payload?.Items.Select(item => item.Code));
            if (expectedContentType == MediaTypes.ToonUtf8)
            {
                Assert.Contains("Accept", response.Headers.Vary);
            }
        }
    }

    [Theory]
    [InlineData("/v1/test-failures/404", HttpStatusCode.NotFound, "not_found")]
    [InlineData("/v1/test-failures/422", HttpStatusCode.UnprocessableEntity, "validation_failed")]
    [InlineData("/v1/test-failures/500", HttpStatusCode.InternalServerError, "server_error")]
    [InlineData("/missing", HttpStatusCode.NotFound, "not_found")]
    public async Task ErrorRendererNegotiatesToonAndVaryAccept(string path, HttpStatusCode status, string code)
    {
        await using var app = TestApi.Create();
        using var api = await app.StartClientAsync();
        using var response = await SendAsync(api, HttpMethod.Get, path, MediaTypes.Toon);
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(MediaTypes.ToonUtf8, response.Content.Headers.ContentType?.ToString());
        Assert.Contains("Accept", response.Headers.Vary);
        var text = await response.Content.ReadAsStringAsync(TestApi.Cancellation);
        var node = ToonCodec.DecodeNode(text)!.AsObject();
        Assert.Equal(code, node["code"]?.GetValue<string>());
        Assert.False(string.IsNullOrWhiteSpace(node["request_id"]?.GetValue<string>()));
    }

    [Fact]
    public async Task ToonRequestBodiesDecodeTypedModelsAndPatchFields()
    {
        await using var app = CreateApp();
        using var api = await app.StartClientAsync();
        var postToon = """
            display_name: Gear Box
            kind: high_priority
            items[2]{code,count}:
              A-1,2
              B-2,4
            """;
        using var created = await SendAsync(api, HttpMethod.Post, "/v1/negotiation/create", MediaTypes.Toon, postToon, MediaTypes.Toon);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        Assert.Equal(MediaTypes.ToonUtf8, created.Content.Headers.ContentType?.ToString());
        var decoded = ToonCodec.Decode<NegotiationProbeController.SamplePayload>(await created.Content.ReadAsStringAsync(TestApi.Cancellation), JsonOptions);
        Assert.Equal("Gear Box", decoded?.DisplayName);
        Assert.Equal(NegotiationProbeController.SampleKind.HighPriority, decoded?.Kind);
        Assert.Equal(2, decoded?.Items.Count);
        Assert.Equal(4, decoded?.Items[1].Count);

        var patchToon = """
            display_name: Renamed
            notes: null
            """;
        using var patched = await SendAsync(api, HttpMethod.Patch, "/v1/negotiation/patch", MediaTypes.Toon, patchToon, MediaTypes.Toon);
        Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
        var patchNode = ToonCodec.DecodeNode(await patched.Content.ReadAsStringAsync(TestApi.Cancellation))!.AsObject();
        Assert.Equal("Renamed", patchNode["display_name"]?.GetValue<string>());
        Assert.True(patchNode.ContainsKey("notes"));
        Assert.Null(patchNode["notes"]);
        Assert.False(patchNode.ContainsKey("count"));

        var encodedPatch = ToonCodec.Encode(new NegotiationProbeController.SamplePatch(new("Solo"), default, default), JsonOptions);
        var encodedNode = ToonCodec.DecodeNode(encodedPatch)!.AsObject();
        Assert.Equal(["display_name"], encodedNode.Select(property => property.Key));
    }

    [Theory]
    [InlineData("display_name: Bolt\nkind: high_priority\nitems[0]:\nextra: 1", "extra", "The extra field is not allowed.")]
    [InlineData("display_name: Bolt\nkind: high_priority\nitems[1]{code,count}:\n  A,\"bad\"", "items.0.count", "The items.0.count field has an invalid type.")]
    [InlineData("display_name: \"unterminated", "body", "The request body must be valid TOON.")]
    [InlineData("items[2]{code,count}:\n  A,1", "body", "The request body must be valid TOON.")]
    [InlineData("null", "body", "The request body must be valid TOON.")]
    [InlineData("\"just-a-string\"", "body", "The request body must be valid TOON.")]
    public async Task InvalidToonBodiesReturnExactValidationErrors(string toon, string field, string message)
    {
        await using var app = CreateApp();
        using var api = await app.StartClientAsync();
        using var response = await SendAsync(api, HttpMethod.Post, "/v1/negotiation/create", MediaTypes.Toon, toon, MediaTypes.Toon);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(MediaTypes.ToonUtf8, response.Content.Headers.ContentType?.ToString());
        var body = ToonCodec.DecodeNode(await response.Content.ReadAsStringAsync(TestApi.Cancellation))!.AsObject();
        Assert.Equal("validation_failed", body["code"]?.GetValue<string>());
        Assert.Equal(message, body["errors"]?[field]?[0]?.GetValue<string>());
    }

    [Fact]
    public async Task InvalidUtf8ToonBodyAndVaryAcceptDedupAreHandled()
    {
        IHeaderDictionary headers = new HeaderDictionary { ["Vary"] = "Accept-Encoding, Accept" };
        MediaTypes.AppendVaryAccept(headers);
        Assert.Single(headers.Vary);

        IHeaderDictionary starHeaders = new HeaderDictionary { ["Vary"] = "*" };
        MediaTypes.AppendVaryAccept(starHeaders);
        Assert.Single(starHeaders.Vary);

        await using var app = CreateApp();
        using var api = await app.StartClientAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/negotiation/create")
        {
            Content = new ByteArrayContent([0xFF, 0xFE, 0xFD]),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(MediaTypes.Toon);
        request.Headers.TryAddWithoutValidation("Accept", MediaTypes.Toon);

        using var response = await api.SendAsync(request, TestApi.Cancellation);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = ToonCodec.DecodeNode(await response.Content.ReadAsStringAsync(TestApi.Cancellation))!.AsObject();
        Assert.Equal("The request body must be valid TOON.", body["errors"]?["body"]?[0]?.GetValue<string>());
    }

    [Fact]
    public async Task BinaryResponsesAreNotTranscodedWhenAcceptIsToon()
    {
        await using var app = CreateApp();
        using var api = await app.StartClientAsync();
        using var response = await SendAsync(api, HttpMethod.Get, "/v1/negotiation/binary", MediaTypes.Toon);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/octet-stream", response.Content.Headers.ContentType?.ToString());
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, await response.Content.ReadAsByteArrayAsync(TestApi.Cancellation));
    }

    [Theory]
    [InlineData(MediaTypes.Json, MediaTypes.JsonUtf8)]
    [InlineData(MediaTypes.Toon, MediaTypes.ToonUtf8)]
    public async Task HeadErrorReturnsStatusAndContentTypeWithoutBody(string accept, string expectedContentType)
    {
        await using var app = TestApi.Create();
        using var api = await app.StartClientAsync();
        using var response = await SendAsync(api, HttpMethod.Head, "/missing", accept);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(expectedContentType, response.Content.Headers.ContentType?.ToString());
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(TestApi.Cancellation));
    }

    [Fact]
    public async Task ClientCanceledRequestSetsStatus499()
    {
        await using var app = TestApi.Create();
        var renderer = app.Service<ErrorRenderer>();
        using var aborted = new CancellationTokenSource();
        await aborted.CancelAsync();
        var context = new DefaultHttpContext { RequestAborted = aborted.Token };
        context.Response.Body = new MemoryStream();

        var handled = await renderer.TryHandleAsync(context, new OperationCanceledException(aborted.Token), TestApi.Cancellation);

        Assert.True(handled);
        Assert.Equal(499, context.Response.StatusCode);
    }

    [Fact]
    public void RewriteRequestIdUpdatesToonErrorPayload()
    {
        var original = Encoding.UTF8.GetBytes(ToonCodec.Encode(
            new ErrorBody("Bad Gateway", "bad_gateway", "old-id"), JsonOptions));
        var updated = ToonCodec.RewriteRequestId(original, "new-id");
        var decoded = ToonCodec.DecodeNode(Encoding.UTF8.GetString(updated))!.AsObject();
        Assert.Equal("new-id", decoded["request_id"]?.GetValue<string>());
        Assert.Equal("bad_gateway", decoded["code"]?.GetValue<string>());
        Assert.Throws<ToonFormatException>(() => ToonCodec.RewriteRequestId(Encoding.UTF8.GetBytes("hello"), "id"));
    }

    [Fact]
    public async Task NegotiationMiddlewareDoesNotMutateHeadersWhenResponseAlreadyStarted()
    {
        var middleware = new NegotiationMiddleware(Options.Create(new HttpOptions()));
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Headers.Accept = MediaTypes.Toon;
        var startedFeature = new StartedResponseFeature();
        context.Features.Set<IHttpResponseFeature>(startedFeature);
        var output = new MemoryStream();
        context.Response.Body = output;

        await middleware.InvokeAsync(context, static async ctx =>
        {
            ctx.Response.ContentType = MediaTypes.JsonUtf8;
            await ctx.Response.Body.WriteAsync("{\"ok\":true}"u8.ToArray(), TestApi.Cancellation).ConfigureAwait(false);
        });

        Assert.Equal(MediaTypes.JsonUtf8, context.Response.ContentType);
        Assert.Equal("{\"ok\":true}", Encoding.UTF8.GetString(output.ToArray()));
    }

    private sealed class StartedResponseFeature : HttpResponseFeature
    {
        public override bool HasStarted => true;
    }

    private static WebApplication CreateApp() => TestApi.Create(NegotiationProbeController.Setup());

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        string accept,
        string? body = null,
        string? contentType = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.TryAddWithoutValidation("Accept", accept);
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, new MediaTypeHeaderValue(contentType ?? MediaTypes.Json));
        }

        return await client.SendAsync(request, TestApi.Cancellation).ConfigureAwait(false);
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions();
        HttpKernel.Json(options);
        PatchFieldJson.Configure(options);
        return options;
    }
}
