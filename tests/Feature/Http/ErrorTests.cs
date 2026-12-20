using Larasharp.Framework.Authorization;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Tests.Support.Http;
using Microsoft.AspNetCore.Http.Features;
using System.Net;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Feature.Http;

public sealed class ErrorTests
{
    [Theory]
    [InlineData("/v1/denied", HttpStatusCode.Forbidden, "forbidden")]
    [InlineData("/v1/file-error", HttpStatusCode.InternalServerError, "server_error")]
    public async Task OnlyPolicyDenialsBecomeForbidden(string path, HttpStatusCode expected, string code)
    {
        await using var app = TestApi.Create(new ApplicationBuilderOptions
        {
            Services = TestRoutes.Controllers(typeof(FailureController)),
        });
        using var api = await app.StartClientAsync();
        using var response = await api.GetPathAsync(path);
        var body = await TestApi.ReadAsync(response);
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(code, body["code"]?.GetValue<string>());
        Assert.DoesNotContain("private", body.ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(401, "unauthenticated", "Unauthenticated.")]
    [InlineData(403, "forbidden", "This action is unauthorized.")]
    [InlineData(404, "not_found", "Not Found")]
    [InlineData(409, "conflict", "Conflict")]
    [InlineData(429, "too_many_requests", "Too Many Attempts.")]
    [InlineData(500, "server_error", "Server Error")]
    [InlineData(502, "bad_gateway", "Bad Gateway")]
    [InlineData(503, "service_unavailable", "Service Unavailable")]
    public async Task EveryErrorHasTheStandardShape(int status, string code, string message)
    {
        await using var app = TestApi.Create();
        using var api = await app.StartClientAsync();
        using var response = await api.GetPathAsync("/v1/test-failures/" + status);
        var body = await TestApi.ReadAsync(response);
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("application/json; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        Assert.Equal(message, body["message"]?.GetValue<string>());
        Assert.Equal(code, body["code"]?.GetValue<string>());
        Assert.Equal(response.Headers.GetValues(RequestContext.RequestIdHeader).Single(), body["request_id"]?.GetValue<string>());
        Assert.Equal(["code", "message", "request_id"], body.Select(property => property.Key).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ValidationErrorsListEveryFieldAndSummarizeTheRest()
    {
        await using var app = TestApi.Create();
        using var api = await app.StartClientAsync();
        using var response = await api.GetPathAsync("/v1/test-failures/422");
        var body = await TestApi.ReadAsync(response);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("validation_failed", body["code"]?.GetValue<string>());
        Assert.Equal("The name field is required. (and 2 more errors)", body["message"]?.GetValue<string>());
        Assert.Equal("The sku field format is invalid.", body["errors"]?["parts.0.sku"]?[1]?.GetValue<string>());
    }

    [Fact]
    public async Task RetryAfterAccompaniesThrottledAndUnavailableResponses()
    {
        await using var app = TestApi.Create();
        using var api = await app.StartClientAsync();
        using var throttled = await api.GetPathAsync("/v1/test-failures/429");
        using var unavailable = await api.GetPathAsync("/v1/test-failures/503");
        Assert.Equal("30", throttled.Headers.GetValues("Retry-After").Single());
        Assert.Equal("120", unavailable.Headers.GetValues("Retry-After").Single());
    }

    [Fact]
    public async Task ServerErrorsHideDetailsOutsideDevelopment()
    {
        await using var app = TestApi.Create();
        using var api = await app.StartClientAsync();
        using var response = await api.GetPathAsync("/v1/test-failures/500");
        var text = await response.Content.ReadAsStringAsync(TestApi.Cancellation);
        Assert.DoesNotContain("secret", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("exception", text, StringComparison.Ordinal);
        Assert.DoesNotContain("trace", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ServerErrorsShowDetailsInDevelopment()
    {
        await using var app = TestApi.Create(environment: "Development");
        using var api = await app.StartClientAsync();
        using var response = await api.GetPathAsync("/v1/test-failures/500");
        var body = await TestApi.ReadAsync(response);
        Assert.Equal("Server Error", body["message"]?.GetValue<string>());
        Assert.Equal(typeof(InvalidOperationException).FullName, body["exception"]?.GetValue<string>());
        Assert.NotEmpty(body["trace"]!.AsArray());
    }

    [Theory]
    [InlineData("GET", "/missing", 404, "not_found")]
    [InlineData("DELETE", "/health", 405, "method_not_allowed")]
    [InlineData("GET", "/v1/test-widgets/abc", 404, "not_found")]
    [InlineData("GET", "/v1/test-widgets/999", 404, "not_found")]
    public async Task RoutingFailuresUseTheStandardShape(string method, string path, int status, string code)
    {
        await using var app = TestApi.Create();
        using var api = await app.StartClientAsync();
        using var response = await api.SendJsonAsync(new HttpMethod(method), path);
        var body = await TestApi.ReadAsync(response);
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal(code, body["code"]?.GetValue<string>());
        Assert.NotNull(response.Headers.GetValues(app.Service<Microsoft.Extensions.Options.IOptions<HttpOptions>>().Value.VersionHeader).Single());
    }

    [Fact]
    public async Task ServerRejectionsInFrontOfTheHandlerUseTheStandardShape()
    {
        await using var app = TestApi.Create(Widgets.Setup(options => options.MaxRequestBodyBytes = 100));
        using var api = await app.StartClientAsync();
        using var large = await api.SendJsonAsync(HttpMethod.Post, "/v1/test-widgets", "{\"name\":\"" + new string('a', 200) + "\"}");
        using var form = new StringContent("name=a");
        using var text = await api.PostAsync(new Uri("/v1/test-widgets", UriKind.Relative), form, TestApi.Cancellation);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, large.StatusCode);
        Assert.Equal("payload_too_large", (await TestApi.ReadAsync(large))["code"]?.GetValue<string>());
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, text.StatusCode);
        Assert.Equal("unsupported_media_type", (await TestApi.ReadAsync(text))["code"]?.GetValue<string>());
    }

    [Fact]
    public async Task RepeatedServerErrorsAreReportedOncePerWindow()
    {
        var time = new ManualTime();
        using var logs = new LogCapture();
        await using var app = TestApi.Create(Widgets.Setup(services: services =>
        {
            services.AddSingleton<TimeProvider>(time);
            services.AddSingleton<ILoggerProvider>(logs);
        }));
        using var api = await app.StartClientAsync();
        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var response = await api.GetPathAsync("/v1/test-failures/500");
        }

        time.Advance(TimeSpan.FromMinutes(1));
        using (await api.GetPathAsync("/v1/test-failures/500"))
        using (await api.GetPathAsync("/v1/test-failures/404"))
        {
            Assert.Equal(2, logs.Errors.Count(entry => entry.Contains("HTTP 500 server_error", StringComparison.Ordinal)));
            Assert.DoesNotContain(logs.Errors, entry => entry.StartsWith("HTTP 404 ", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task UnknownAndDeniedRequestsAreCounted()
    {
        using var listener = new System.Diagnostics.Metrics.MeterListener();
        var denials = 0L;
        listener.InstrumentPublished = (instrument, meter) =>
        {
            if (instrument.Meter.Name == ErrorReporter.MeterName)
            {
                meter.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, value, _, _) => Interlocked.Add(ref denials, value));
        listener.Start();
        await using var app = TestApi.Create();
        using var api = await app.StartClientAsync();
        using (await api.GetPathAsync("/v1/test-failures/401"))
        using (await api.GetPathAsync("/v1/test-failures/403"))
        using (await api.GetPathAsync("/v1/test-failures/404"))
        {
            Assert.True(Interlocked.Read(ref denials) >= 2);
        }
    }

    [Fact]
    public async Task WriteStatusCountsUnauthorizedAndForbiddenDenials()
    {
        await using var app = TestApi.Create();
        var meters = app.Service<System.Diagnostics.Metrics.IMeterFactory>();
        using var listener = new System.Diagnostics.Metrics.MeterListener();
        var denials = 0L;
        listener.InstrumentPublished = (instrument, meter) =>
        {
            if (instrument.Meter.Name == ErrorReporter.MeterName && ReferenceEquals(instrument.Meter.Scope, meters))
                meter.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, value, _, _) => Interlocked.Add(ref denials, value));
        listener.Start();

        var renderer = app.Service<ErrorRenderer>();
        foreach (var status in new[] { 401, 403, 404 })
        {
            var context = new DefaultHttpContext();
            context.Response.Body = new MemoryStream();
            context.Response.StatusCode = status;
            await renderer.WriteStatusAsync(context);
        }

        Assert.Equal(2, Interlocked.Read(ref denials));
    }

    [Fact]
    public async Task ErrorReporterPrunesExpiredEntries()
    {
        var time = new ManualTime();
        await using var app = TestApi.Create(Widgets.Setup(services: services =>
            services.AddSingleton<TimeProvider>(time)));
        var reporter = app.Service<ErrorReporter>();
        var context = new DefaultHttpContext();

        reporter.Report(context, new HttpException("first failure", new InvalidOperationException("one")));
        reporter.Report(context, new HttpException("second failure", new InvalidOperationException("two")));
        Assert.Equal(2, reporter.TrackedCount);

        time.Advance(TimeSpan.FromMinutes(1));
        reporter.Report(context, new HttpException("third failure", new InvalidOperationException("three")));
        Assert.Equal(1, reporter.TrackedCount);
    }

    [Fact]
    public async Task ValidationExceptionWithEmptyFieldMessagesRendersFallbackMessage()
    {
        await using var app = TestApi.Create();
        var renderer = app.Service<ErrorRenderer>();
        var context = new DefaultHttpContext();
        var stream = new MemoryStream();
        context.Response.Body = stream;

        await renderer.WriteAsync(
            context,
            HttpException.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal) { ["email"] = [] }));

        stream.Position = 0;
        var body = (await JsonNode.ParseAsync(stream, cancellationToken: TestApi.Cancellation))!.AsObject();
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, context.Response.StatusCode);
        Assert.Equal("validation_failed", body["code"]?.GetValue<string>());
        Assert.False(string.IsNullOrWhiteSpace(body["message"]?.GetValue<string>()));
    }

    [Fact]
    public async Task AuthorizationExceptionRendersCustomStatusCodeAndMessage()
    {
        await using var app = TestApi.Create();
        var renderer = app.Service<ErrorRenderer>();
        var context = new DefaultHttpContext();
        var stream = new MemoryStream();
        context.Response.Body = stream;

        await renderer.WriteAsync(
            context,
            new AuthorizationException(AuthorizationResponse.DenyWithStatus(402, "Upgrade plan.", "payment_required")));

        stream.Position = 0;
        var body = (await JsonNode.ParseAsync(stream, cancellationToken: TestApi.Cancellation))!.AsObject();
        Assert.Equal(402, context.Response.StatusCode);
        Assert.Equal("payment_required", body["code"]?.GetValue<string>());
        Assert.Equal("Upgrade plan.", body["message"]?.GetValue<string>());
    }

    [Fact]
    public async Task TryHandleReturnsFalseWhenResponseHasStarted()
    {
        await using var app = TestApi.Create();
        var renderer = app.Service<ErrorRenderer>();
        var context = new DefaultHttpContext();
        context.Features.Set<IHttpResponseFeature>(new StartedResponseFeature());

        var handled = await renderer.TryHandleAsync(context, HttpException.NotFound(), TestApi.Cancellation);
        Assert.False(handled);
    }

    [Fact]
    public async Task TryHandleReturnsTrueWithoutLoggingWhenClientDisconnects()
    {
        using var logs = new LogCapture();
        await using var app = TestApi.Create(Widgets.Setup(services: services =>
            services.AddSingleton<ILoggerProvider>(logs)));
        var renderer = app.Service<ErrorRenderer>();
        using var aborted = new CancellationTokenSource();
        await aborted.CancelAsync();
        var body = new MemoryStream();
        var context = new DefaultHttpContext { RequestAborted = aborted.Token };
        context.Response.Body = body;

        var handled = await renderer.TryHandleAsync(context, new OperationCanceledException(aborted.Token), TestApi.Cancellation);

        Assert.True(handled);
        Assert.Empty(logs.Errors);
        Assert.Equal(0, body.Length);
    }

    [Fact]
    public async Task ZeroErrorReportWindowReportsEveryServerErrorAndSweeps()
    {
        var time = new ManualTime();
        using var logs = new LogCapture();
        await using var app = TestApi.Create(Widgets.Setup(
            options => options.ErrorReportWindow = TimeSpan.Zero,
            services =>
            {
                services.AddSingleton<TimeProvider>(time);
                services.AddSingleton<ILoggerProvider>(logs);
            }));
        var reporter = app.Service<ErrorReporter>();
        var context = new DefaultHttpContext();
        var error = new HttpException("boom", new InvalidOperationException("same"));

        reporter.Report(context, error);
        reporter.Report(context, error);
        Assert.Equal(2, logs.Errors.Count(entry => entry.Contains("HTTP 500 server_error", StringComparison.Ordinal)));

        time.Advance(TimeSpan.FromMinutes(1));
        reporter.Report(context, new HttpException("other", new InvalidOperationException("different")));
        Assert.Equal(1, reporter.TrackedCount);
    }

    internal static JsonObject Errors(JsonObject body) => body["errors"]?.AsObject() ?? [];

    private sealed class StartedResponseFeature : IHttpResponseFeature
    {
        public int StatusCode { get; set; } = StatusCodes.Status200OK;
        public string? ReasonPhrase { get; set; }
        public IHeaderDictionary Headers { get; set; } = new HeaderDictionary();
        public Stream Body { get; set; } = Stream.Null;
        public bool HasStarted => true;
        public void OnStarting(Func<object, Task> callback, object state) { }
        public void OnCompleted(Func<object, Task> callback, object state) { }
    }
}
