using Larasharp.Framework.Http.Client;
using Larasharp.Framework.Http.ContentNegotiation;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Http;
using System.Net;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Unit.Http;

public sealed class HttpClientTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SupportsAllHttpVerbsAndSendAsync()
    {
        using var http = new FakeHttpClient();
        http.RespondJson(new { ok = true });

        await http.GetAsync("https://api.example.test/items", Token);
        await http.PostAsync("https://api.example.test/items", new { name = "bolt" }, Token);
        await http.PutAsync("https://api.example.test/items/1", new { name = "nut" }, Token);
        await http.PatchAsync("https://api.example.test/items/1", new { name = "washer" }, Token);
        await http.DeleteAsync("https://api.example.test/items/1", new { reason = "obsolete" }, Token);
        await http.SendAsync(HttpMethod.Options, "https://api.example.test/items", null, Token);

        var methods = http.Recorded.Select(request => request.Method).ToArray();
        Assert.Equal([HttpMethod.Get, HttpMethod.Post, HttpMethod.Put, HttpMethod.Patch, HttpMethod.Delete, HttpMethod.Options], methods);
        Assert.Contains("obsolete", http.Recorded[4].Body, StringComparison.Ordinal);
        http.AssertSentCount(6);
    }

    [Fact]
    public async Task PendingRequestIsImmutableAndMergesBaseUrlAndQueryParameters()
    {
        using var http = new FakeHttpClient();
        http.RespondText("ok");

        var shared = http
            .BaseUrl("https://api.example.test/v1/")
            .WithHeader("X-Shared", "yes")
            .WithQuery([new KeyValuePair<string, string?>("team", "core"), new KeyValuePair<string, string?>("ignored", null)]);

        await shared
            .WithHeader("X-Branch", "a")
            .WithQuery("q", "hello world&more")
            .GetAsync("/widgets?existing=1#top", Token);

        await shared
            .WithQuery("empty", string.Empty)
            .GetAsync("widgets", Token);

        await shared.GetAsync("https://other.example.test/absolute?x=1", Token);

        Assert.Equal("https://api.example.test/v1/widgets?existing=1&team=core&q=hello%20world%26more#top", http.Recorded[0].Uri?.AbsoluteUri);
        Assert.Equal("yes", http.Recorded[0].Header("X-Shared"));
        Assert.Equal("a", http.Recorded[0].Header("X-Branch"));

        Assert.Equal("https://api.example.test/v1/widgets?team=core&empty=", http.Recorded[1].Uri?.AbsoluteUri);
        Assert.Null(http.Recorded[1].Header("X-Branch"));

        Assert.Equal("https://other.example.test/absolute?x=1&team=core", http.Recorded[2].Uri?.AbsoluteUri);
    }

    [Fact]
    public async Task SendsAuthHeadersCustomHeadersAndAcceptMediaTypes()
    {
        using var http = new FakeHttpClient();
        http.RespondText("ok");

        await http.WithToken("secret-1").AcceptJson().GetAsync("https://api.example.test/a", Token);
        await http.WithToken("tok-2", "Token").AcceptToon().GetAsync("https://api.example.test/b", Token);
        await http.WithBasicAuth("alice", "s3cr3t").Accept("application/xml").GetAsync("https://api.example.test/c", Token);
        await http
            .WithHeader("X-One", "1")
            .WithHeaders([new KeyValuePair<string, string>("X-Two", "2"), new KeyValuePair<string, string>("x-one", "override")])
            .GetAsync("https://api.example.test/d", Token);

        Assert.Equal("Bearer secret-1", http.Recorded[0].Header("Authorization"));
        Assert.Equal("application/json", http.Recorded[0].Header("Accept"));

        Assert.Equal("Token tok-2", http.Recorded[1].Header("Authorization"));
        Assert.Equal("text/toon", http.Recorded[1].Header("Accept"));

        var expectedBasic = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("alice:s3cr3t"));
        Assert.Equal(expectedBasic, http.Recorded[2].Header("Authorization"));
        Assert.Equal("application/xml", http.Recorded[2].Header("Accept"));

        Assert.Equal("override", http.Recorded[3].Header("X-One"));
        Assert.Equal("2", http.Recorded[3].Header("X-Two"));
    }

    [Fact]
    public async Task SerializesJsonFormRawBodyCustomContentAndHttpContent()
    {
        using var http = new FakeHttpClient();
        http.RespondText("ok");

        await http.AsJson().PostAsync("https://api.example.test/json", new SamplePayload("Hex Bolt", SampleKind.FastenerPart), Token);
        await http.AsForm().PostAsync("https://api.example.test/form-nullable", new Dictionary<string, string?> { ["grant_type"] = "client_credentials", ["scope"] = "read write" }, Token);
        await http.AsForm().PostAsync("https://api.example.test/form-string", new Dictionary<string, string> { ["k"] = "v" }, Token);
        await http.Request().WithBody("<ping/>", "application/xml").PostAsync("https://api.example.test/raw", null, Token);
        await http.Request().WithContent(() => new StringContent("custom-payload", Encoding.UTF8, "text/csv")).PostAsync("https://api.example.test/factory", null, Token);

        using var directContent = new StringContent("direct-body", Encoding.UTF8, "text/markdown");
        await http.PostAsync("https://api.example.test/content", directContent, Token);

        Assert.Equal("application/json", http.Recorded[0].ContentType);
        Assert.Equal("""{"display_name":"Hex Bolt","item_kind":"fastener_part"}""", http.Recorded[0].Body);

        Assert.Equal("application/x-www-form-urlencoded", http.Recorded[1].ContentType);
        Assert.Equal("grant_type=client_credentials&scope=read+write", http.Recorded[1].Body);

        Assert.Equal("k=v", http.Recorded[2].Body);
        Assert.Equal("application/xml", http.Recorded[3].ContentType);
        Assert.Equal("<ping/>", http.Recorded[3].Body);
        Assert.Equal("text/csv", http.Recorded[4].ContentType);
        Assert.Equal("custom-payload", http.Recorded[4].Body);
        Assert.Equal("text/markdown", http.Recorded[5].ContentType);
        Assert.Equal("direct-body", http.Recorded[5].Body);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            http.AsForm().PostAsync("https://api.example.test/bad-form", new SamplePayload("Bad", SampleKind.FastenerPart), Token));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, true, true, false, false, false, false, false, false)]
    [InlineData(HttpStatusCode.Created, true, false, true, false, false, false, false, false)]
    [InlineData(HttpStatusCode.NoContent, true, false, false, true, false, false, false, false)]
    [InlineData(HttpStatusCode.Found, false, false, false, false, true, false, false, false)]
    [InlineData(HttpStatusCode.BadRequest, false, false, false, false, false, true, true, false)]
    [InlineData(HttpStatusCode.InternalServerError, false, false, false, false, false, true, false, true)]
    public async Task ResponseExposesAccurateStatusFlags(
        HttpStatusCode code,
        bool successful,
        bool ok,
        bool created,
        bool noContent,
        bool redirect,
        bool failed,
        bool clientError,
        bool serverError)
    {
        using var http = new FakeHttpClient();
        http.Respond(_ => new HttpResponseMessage(code));

        var response = await http.GetAsync("https://api.example.test/status", Token);

        Assert.Equal((int)code, response.Status);
        Assert.Equal(code, response.StatusCode);
        Assert.Equal(successful, response.Successful);
        Assert.Equal(ok, response.Ok);
        Assert.Equal(created, response.Created);
        Assert.Equal(noContent, response.NoContent);
        Assert.Equal(redirect, response.Redirect);
        Assert.Equal(failed, response.Failed);
        Assert.Equal(clientError, response.ClientError);
        Assert.Equal(serverError, response.ServerError);
    }

    [Fact]
    public async Task ResponseDecodesHeadersJsonJsonNodeAndThrowBehavior()
    {
        using var http = new FakeHttpClient();
        http.Respond(_ =>
        {
            var message = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"display_name":"Gear","item_kind":"fastener_part"}""", Encoding.UTF8, "application/json"),
            };
            message.Headers.Add("X-Trace", ["a", "b"]);
            return message;
        });

        var ok = await http.GetAsync("https://api.example.test/item", Token);
        Assert.Same(ok, ok.Throw());
        Assert.Same(ok, ok.Throw((_, _) => Assert.Fail("Should not invoke callback on success.")));
        Assert.Equal("a, b", ok.Header("x-trace"));
        Assert.Null(ok.Header("X-Missing"));
        Assert.Equal("application/json", ok.ContentType);
        Assert.Equal(HttpMethod.Get, ok.RequestMethod);
        Assert.Equal("https://api.example.test/item", ok.RequestUri?.AbsoluteUri);
        Assert.False(ok.Bytes.IsEmpty);

        var decoded = ok.Json<SamplePayload>();
        Assert.Equal(new SamplePayload("Gear", SampleKind.FastenerPart), decoded);
        Assert.Equal("Gear", ok.JsonNode()?["display_name"]?.GetValue<string>());

        var customOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        Assert.NotNull(ok.Json<Dictionary<string, string>>(customOptions));

        http.Respond(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        var empty = await http.DeleteAsync("https://api.example.test/item", null, Token);
        Assert.Null(empty.Json<SamplePayload>());
        Assert.Null(empty.JsonNode());

        http.RespondText("missing", HttpStatusCode.NotFound);
        var failed = await http.GetAsync("https://api.example.test/missing", Token);
        var error = Assert.Throws<HttpClientException>(() => failed.Throw());
        Assert.Same(failed, error.Response);
        Assert.Equal(404, error.Status);
        Assert.Equal(HttpStatusCode.NotFound, error.StatusCode);
        Assert.Equal("HTTP 404 returned from GET https://api.example.test/missing", error.Message);

        HttpClientResponse? observedResponse = null;
        HttpClientException? observedError = null;
        var callbackError = Assert.Throws<HttpClientException>(() => failed.Throw((res, ex) =>
        {
            observedResponse = res;
            observedError = ex;
        }));
        Assert.Same(failed, observedResponse);
        Assert.Same(callbackError, observedError);

        await Assert.ThrowsAsync<HttpClientException>(() =>
            http.Request().Throw().GetAsync("https://api.example.test/auto-throw", Token));

        Assert.Equal(500, new HttpClientException().Status);
        Assert.Equal("custom", new HttpClientException("custom").Message);
        Assert.NotNull(new HttpClientException("wrapped", new InvalidOperationException()).InnerException);
    }

    [Fact]
    public async Task TimeoutCancelsSlowRequestAndCanBeRetriedUsingManualTime()
    {
        var time = new SignalingTime();
        using var http = new FakeHttpClient(time);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        http.Respond(async (_, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(TimeSpan.FromSeconds(10), time, ct).ConfigureAwait(false);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        var pending = http.Timeout(TimeSpan.FromSeconds(2)).GetAsync("https://api.example.test/slow", Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(60), Token);
        time.Advance(TimeSpan.FromSeconds(2));

        await Assert.ThrowsAsync<TaskCanceledException>(() => pending);

        var attempts = 0;
        var firstAttemptStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        http.Respond(async (_, ct) =>
        {
            if (Interlocked.Increment(ref attempts) == 1)
            {
                firstAttemptStarted.TrySetResult();
                await Task.Delay(TimeSpan.FromSeconds(10), time, ct).ConfigureAwait(false);
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("recovered") };
        });

        var retried = http.Timeout(TimeSpan.FromSeconds(1)).Retry(1, TimeSpan.Zero).GetAsync("https://api.example.test/flaky", Token);
        await firstAttemptStarted.Task.WaitAsync(TimeSpan.FromSeconds(60), Token);
        time.Advance(TimeSpan.FromSeconds(1));

        var recovered = await retried.ConfigureAwait(true);
        Assert.True(recovered.Ok);
        Assert.Equal("recovered", recovered.Body);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task RetryHandlesServerErrorsRetryAfterNetworkExceptionsCustomPredicatesAndExhaustion()
    {
        var time = new SignalingTime();
        using var http = new FakeHttpClient(time);
        var contentBuilds = 0;

        http.RespondSequence(
            _ => new HttpResponseMessage(HttpStatusCode.InternalServerError),
            _ => new HttpResponseMessage(HttpStatusCode.BadGateway),
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok-after-5xx") });

        var after5xx = await http
            .Request()
            .WithContent(() => new StringContent($"attempt-{Interlocked.Increment(ref contentBuilds)}"))
            .Retry(2, TimeSpan.Zero)
            .PostAsync("https://api.example.test/retry-5xx", null, Token);

        Assert.True(after5xx.Ok);
        Assert.Equal("ok-after-5xx", after5xx.Body);
        Assert.Equal(3, contentBuilds);

        http.RespondSequence(
            _ => RetryAfterResponse(HttpStatusCode.TooManyRequests, "5"),
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("after-429") });

        time.ResetTimerSignal();
        var rateLimited = http.Retry(1).PostAsync("https://api.example.test/rate-limit", new SamplePayload("Retry", SampleKind.FastenerPart), Token);
        Assert.Equal(TimeSpan.FromSeconds(5), await time.WaitForTimerAsync(Token));
        time.Advance(TimeSpan.FromSeconds(4));
        Assert.False(rateLimited.IsCompleted);
        time.Advance(TimeSpan.FromSeconds(1));
        var after429 = await rateLimited.ConfigureAwait(true);
        Assert.Equal("after-429", after429.Body);

        http.RespondSequence(
            _ => throw new HttpRequestException("transient network failure"),
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("after-net-error") });

        var afterNetError = await http.Retry(1, TimeSpan.Zero).GetAsync("https://api.example.test/net", Token);
        Assert.Equal("after-net-error", afterNetError.Body);

        http.RespondSequence(
            _ => new HttpResponseMessage(HttpStatusCode.Conflict),
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("after-409") });

        var afterCustom = await http
            .Retry(1, TimeSpan.Zero, (res, _) => res?.Status == 409)
            .GetAsync("https://api.example.test/custom", Token);
        Assert.Equal("after-409", afterCustom.Body);

        using var noRetryClient = new FakeHttpClient(time);
        noRetryClient.RespondSequence(
            _ => new HttpResponseMessage(HttpStatusCode.BadRequest),
            _ => new HttpResponseMessage(HttpStatusCode.OK));

        var badRequest = await noRetryClient.Retry(2, TimeSpan.Zero).GetAsync("https://api.example.test/400", Token);
        Assert.Equal(400, badRequest.Status);
        noRetryClient.AssertSentCount(1);

        http.RespondText("still broken", HttpStatusCode.ServiceUnavailable);
        var exhausted = await http.Retry(2, TimeSpan.Zero).GetAsync("https://api.example.test/exhausted", Token);
        Assert.Equal(503, exhausted.Status);

        http.Throw(new HttpRequestException("offline"));
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            http.Retry(1, TimeSpan.Zero).GetAsync("https://api.example.test/down", Token));
    }

    [Fact]
    public async Task FakeHttpClientSupportsPatternsSequencesRegistrationAndAssertions()
    {
        var services = new ServiceCollection();
        using var http = FakeHttpClient.Register(services);
        await using var provider = services.BuildServiceProvider();
        Assert.Same(http, provider.GetRequiredService<IHttpClient>());

        http.AssertNothingSent();

        using var widgetsResponse = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"source":"widgets"}""", Encoding.UTF8, "application/json"),
        };
        widgetsResponse.Headers.TryAddWithoutValidation("X-Source", "pattern");

        using var acceptedResponse = new HttpResponseMessage(HttpStatusCode.Accepted);
        http
            .Respond("https://api.example.test/widgets/*", widgetsResponse)
            .Respond("other.example.test/ping", acceptedResponse)
            .RespondText("fallback", HttpStatusCode.OK);

        var first = await http.GetAsync("https://api.example.test/widgets/42", Token);
        var second = await http.GetAsync("https://api.example.test/widgets/99", Token);
        var third = await http.GetAsync("https://other.example.test/ping", Token);
        var fourth = await http.GetAsync("https://unmatched.example.test/any", Token);

        Assert.Equal("pattern", first.Header("X-Source"));
        Assert.Equal("""{"source":"widgets"}""", second.Body);
        Assert.Equal(HttpStatusCode.Accepted, third.StatusCode);
        Assert.Equal("fallback", fourth.Body);

        http.AssertSentCount(4);
        http.AssertSent(request => request.Uri?.AbsolutePath == "/widgets/42");
        http.AssertNotSent(request => request.Method == HttpMethod.Delete);

        var countFailure = Assert.Throws<InvalidOperationException>(() => http.AssertSentCount(1));
        Assert.Contains("Expected 1 HTTP request(s), found 4.", countFailure.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => http.AssertSent(request => request.Method == HttpMethod.Delete));
        Assert.Throws<InvalidOperationException>(() => http.AssertNotSent(request => request.Method == HttpMethod.Get));
        Assert.Throws<InvalidOperationException>(() => http.AssertNothingSent());

        using var seqFake = new FakeHttpClient();
        seqFake.RespondSequence(_ => new HttpResponseMessage(HttpStatusCode.OK));
        await seqFake.GetAsync("https://api.example.test/once", Token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => seqFake.GetAsync("https://api.example.test/twice", Token));
    }

    [Fact]
    public async Task LarasharpHttpClientTalksToRealLoopbackTestApi()
    {
        await using var app = TestApi.Create(Widgets.Setup(services: services =>
            services.AddHttpClient("widgets", client => client.DefaultRequestHeaders.Add("X-Named-Client", "yes"))));
        await app.StartAsync(Token);
        var baseAddress = app.Urls.Single();
        var client = app.Service<IHttpClient>();

        var created = await client
            .BaseUrl(baseAddress)
            .AcceptJson()
            .PostAsync("/v1/test-widgets", new CreateWidget("Rivet", 12, null, null, null, "ABC", "steel"), Token);

        Assert.True(created.Created);
        var createdWidget = created.Json<Widget>();
        Assert.NotNull(createdWidget);
        Assert.Equal("Rivet", createdWidget.Name);
        Assert.Equal(12, createdWidget.Quantity);

        var fetched = await client
            .Request("widgets")
            .BaseUrl(baseAddress)
            .GetAsync($"/v1/test-widgets/{createdWidget.Id}", Token);
        Assert.True(fetched.Ok);
        Assert.Equal(createdWidget.Id, fetched.Json<Widget>()?.Id);

        var patched = await client
            .BaseUrl(baseAddress)
            .PatchAsync($"/v1/test-widgets/{createdWidget.Id}", new Dictionary<string, object?> { ["name"] = "Copper Rivet" }, Token);
        Assert.True(patched.Ok);
        Assert.Equal("Copper Rivet", patched.Json<Widget>()?.Name);

        var notFound = await client
            .BaseUrl(baseAddress)
            .GetAsync("/v1/test-failures/404", Token);
        Assert.True(notFound.ClientError);
        var error = Assert.Throws<HttpClientException>(() => notFound.Throw());
        Assert.Equal(404, error.Status);
        Assert.Contains("/v1/test-failures/404", error.Message, StringComparison.Ordinal);

        await app.StopAsync(Token);
    }

    [Fact]
    public async Task CoversRetryAfterCappingContentRetriesCancellationAndGuards()
    {
        var time = new SignalingTime();
        using var http = new FakeHttpClient(time);

        var defaultOk = await http.BaseUrl("https://api.example.test/items").GetAsync("?page=2", Token);
        Assert.True(defaultOk.Ok);
        Assert.Equal("https://api.example.test/items?page=2", http.Recorded[0].Uri?.AbsoluteUri);

        http.RespondSequence(
            _ => RetryAfterResponse(HttpStatusCode.ServiceUnavailable, "999"),
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("capped") });
        using var body = new StringContent("payload-once", Encoding.UTF8, "text/plain");
        time.ResetTimerSignal();
        var capped = http.Retry(1).PostAsync("https://api.example.test/cap", body, Token);
        Assert.Equal(TimeSpan.FromSeconds(60), await time.WaitForTimerAsync(Token));
        time.Advance(TimeSpan.FromSeconds(59));
        Assert.False(capped.IsCompleted);
        time.Advance(TimeSpan.FromSeconds(1));
        var cappedResponse = await capped.ConfigureAwait(true);
        Assert.Equal("capped", cappedResponse.Body);
        Assert.Equal("payload-once", http.Recorded[^2].Body);
        Assert.Equal("payload-once", http.Recorded[^1].Body);

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            http.Retry(2, TimeSpan.Zero).GetAsync("https://api.example.test/cancelled", cancelled.Token));

        Assert.Throws<ArgumentOutOfRangeException>(() => http.Timeout(TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => http.Retry(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => http.Retry(1, TimeSpan.FromMilliseconds(-1)));
        Assert.Throws<ArgumentException>(() => http.RespondSequence([null!]));
    }

    [Fact]
    public async Task SupportsToonSerializationDecodingFakeStubsAndRealServerRoundTrip()
    {
        using var fake = new FakeHttpClient();
        fake.RespondToon(new SamplePayload("Bolt", SampleKind.FastenerPart));

        var fakeResponse = await fake
            .AsToon()
            .AcceptToon()
            .PostAsync("https://api.example.test/parts", new SamplePayload("Nut", SampleKind.FastenerPart), Token);

        Assert.Equal(MediaTypes.Toon, fake.Recorded[0].ContentType);
        Assert.Equal(MediaTypes.Toon, fake.Recorded[0].Header("Accept"));
        Assert.Contains("display_name: Nut", fake.Recorded[0].Body, StringComparison.Ordinal);
        Assert.Equal(MediaTypes.Toon, fakeResponse.ContentType);
        Assert.Equal(new SamplePayload("Bolt", SampleKind.FastenerPart), fakeResponse.Toon<SamplePayload>());
        Assert.Equal("Bolt", fakeResponse.ToonNode()?["display_name"]?.GetValue<string>());
        Assert.Equal(new SamplePayload("Bolt", SampleKind.FastenerPart), fakeResponse.Data<SamplePayload>());

        fake.Respond(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        var empty = await fake.DeleteAsync("https://api.example.test/parts/1", null, Token);
        Assert.Null(empty.Toon<SamplePayload>());
        Assert.Null(empty.ToonNode());
        Assert.Null(empty.Data<SamplePayload>());

        await using var app = TestApi.Create(NegotiationProbeController.Setup());
        await app.StartAsync(Token);
        var baseAddress = app.Urls.Single();
        var client = app.Service<IHttpClient>();

        var payload = new NegotiationProbeController.SamplePayload(
            "Bracket",
            NegotiationProbeController.SampleKind.HighPriority,
            [new("B-1", 3)]);

        var toonEcho = await client
            .BaseUrl(baseAddress)
            .AsToon()
            .AcceptToon()
            .PostAsync("/v1/negotiation/create", payload, Token);

        Assert.True(toonEcho.Ok);
        Assert.Equal(MediaTypes.Toon, toonEcho.ContentType);
        Assert.Equal("Bracket", toonEcho.Data<NegotiationProbeController.SamplePayload>()?.DisplayName);
        Assert.Equal(3, toonEcho.Toon<NegotiationProbeController.SamplePayload>()?.Items[0].Count);

        var jsonGet = await client
            .BaseUrl(baseAddress)
            .AcceptJson()
            .GetAsync("/v1/negotiation/object", Token);

        Assert.True(jsonGet.Ok);
        Assert.Equal(MediaTypes.Json, jsonGet.ContentType);
        Assert.Equal("alpha", jsonGet.Data<NegotiationProbeController.SamplePayload>()?.DisplayName);

        await app.StopAsync(Token);
    }

    [Fact]
    public async Task CoversContentHeadersDefaultRetryDelaysCharsetsAndRelativeUrls()
    {
        var time = new SignalingTime();
        using var http = new FakeHttpClient(time);

        http.Respond(_ =>
        {
            var message = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("display_name: Bolt\nitem_kind: fastener_part", Encoding.UTF8, MediaTypes.Toon),
            };
            message.Headers.TryAddWithoutValidation("X-Dup", "resp");
            message.Content.Headers.TryAddWithoutValidation("X-Dup", "content");
            message.Content.Headers.ContentType!.CharSet = "not-a-valid-charset";
            return message;
        });

        var res = await http
            .WithHeader("Content-Language", "en-US")
            .WithQuery("a", "1")
            .PostAsync("http://api.example.test/items?", new SamplePayload("Bolt", SampleKind.FastenerPart), Token);

        Assert.Equal("http://api.example.test/items?a=1", http.Recorded[0].Uri?.AbsoluteUri);
        Assert.Equal("en-US", http.Recorded[0].Header("Content-Language"));
        Assert.Equal("resp, content", res.Header("X-Dup"));
        Assert.Equal("Bolt", res.Toon<SamplePayload>(HttpClientResponse.DefaultJsonOptions)?.DisplayName);

        http.Respond(_ => new HttpResponseMessage(HttpStatusCode.Continue));
        var info = await http.Request().WithQuery("b", "2").GetAsync("http://api.example.test/items?x=1&", Token);
        Assert.False(info.Successful);
        Assert.Equal("http://api.example.test/items?x=1&b=2", http.Recorded[1].Uri?.AbsoluteUri);

        http.RespondSequence(
            _ => RetryAfterResponse(HttpStatusCode.ServiceUnavailable, "invalid-date"),
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("recovered") });
        time.ResetTimerSignal();
        var defaultDelayTask = http.Retry(1).GetAsync("http://api.example.test/retry-default", Token);
        Assert.Equal(TimeSpan.FromMilliseconds(100), await time.WaitForTimerAsync(Token));
        time.Advance(TimeSpan.FromMilliseconds(100));
        var defaultDelay = await defaultDelayTask.ConfigureAwait(true);
        Assert.Equal("recovered", defaultDelay.Body);

        http.Respond((_, ct) =>
        {
            time.Advance(TimeSpan.FromSeconds(1));
            throw new OperationCanceledException("cancelled", ct);
        });
        await Assert.ThrowsAsync<TaskCanceledException>(() =>
            http.Timeout(TimeSpan.FromSeconds(1)).GetAsync("http://api.example.test/timeout-wrap", Token));

        using var innerClient = new HttpClient { BaseAddress = new Uri("https://base.example.test/") };
        var standalone = new PendingHttpRequest(_ => innerClient);
        Assert.NotNull(standalone);
        Assert.Equal(new Uri("/relative", UriKind.Relative), HttpRequestBuilder.BuildUri(null, "/relative", []));
        Assert.Equal(new Uri("https://base.example.test"), HttpRequestBuilder.BuildUri("https://base.example.test/", string.Empty, []));
    }

    private static HttpResponseMessage RetryAfterResponse(HttpStatusCode status, string retryAfterSeconds)
    {
        var response = new HttpResponseMessage(status);
        response.Headers.TryAddWithoutValidation("Retry-After", retryAfterSeconds);
        return response;
    }

    private enum SampleKind
    {
        FastenerPart,
    }

    private sealed record SamplePayload(string DisplayName, SampleKind ItemKind);

    private sealed class SignalingTime : TimeProvider
    {
        private readonly ManualTime inner = new();
        private TaskCompletionSource<TimeSpan> timerScheduled = NewSignal();

        public override long TimestampFrequency => inner.TimestampFrequency;
        public override long GetTimestamp() => inner.GetTimestamp();
        public override DateTimeOffset GetUtcNow() => inner.GetUtcNow();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = inner.CreateTimer(callback, state, dueTime, period);
            timerScheduled.TrySetResult(dueTime);
            return timer;
        }

        public Task<TimeSpan> WaitForTimerAsync(CancellationToken cancellationToken) =>
            timerScheduled.Task.WaitAsync(cancellationToken);

        public void ResetTimerSignal() => timerScheduled = NewSignal();

        public void Advance(TimeSpan delay) => inner.Advance(delay);

        private static TaskCompletionSource<TimeSpan> NewSignal() =>
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
