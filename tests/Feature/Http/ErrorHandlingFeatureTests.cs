using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Tests.Support.Http;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using Xunit;

namespace Larasharp.Tests.Feature.Http;

public sealed class ErrorHandlingFeatureTests
{
    [Fact]
    public async Task CustomHttpExceptionAndMappedExceptionsRenderStatusHeadersAndHideServerDetails()
    {
        await using var app = TestApi.Create(new ApplicationBuilderOptions
        {
            Services = WithController(),
            Exceptions = exceptions =>
            {
                exceptions.Map<CustomErrorsController.DomainMissingException, HttpException>(ex => HttpException.NotFound(ex.Message));
            },
        });
        using var api = await app.StartClientAsync();

        using var teapot = await api.GetPathAsync("/v1/custom-errors/teapot");
        var teapotBody = await TestApi.ReadAsync(teapot);
        Assert.Equal((HttpStatusCode)418, teapot.StatusCode);
        Assert.Equal("oolong", teapot.Headers.GetValues("X-Tea").Single());
        Assert.Equal("Short and stout.", teapotBody["message"]?.GetValue<string>());

        using var outage = await api.GetPathAsync("/v1/custom-errors/upstream");
        var outageBody = await TestApi.ReadAsync(outage);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, outage.StatusCode);
        Assert.Equal("45", outage.Headers.GetValues("Retry-After").Single());
        Assert.Equal("Service Unavailable", outageBody["message"]?.GetValue<string>());

        using var mapped = await api.GetPathAsync("/v1/custom-errors/mapped");
        var mappedBody = await TestApi.ReadAsync(mapped);
        Assert.Equal(HttpStatusCode.NotFound, mapped.StatusCode);
        Assert.Equal("Order missing.", mappedBody["message"]?.GetValue<string>());

        var asContract = Assert.IsAssignableFrom<IHttpException>(HttpException.NotFound("missing"));
        Assert.Equal(404, asContract.StatusCode);
        Assert.NotNull(asContract.Headers);

        var translated = ErrorTranslation.Translate(
            new CustomErrorsController.DomainMissingException("translated"),
            app.Service<MessageCatalog>(),
            app.Service<IApplicationExceptionHandler>());
        Assert.Equal(404, translated.Status);
    }

    [Fact]
    public async Task CustomRenderersRenderableExceptionAndRespondUsingCustomizeHttpResponses()
    {
        await using var app = TestApi.Create(new ApplicationBuilderOptions
        {
            Services = WithController(),
            Exceptions = exceptions =>
            {
                exceptions.Render<CustomErrorsController.RenderedByResultException>((CustomErrorsController.RenderedByResultException ex, HttpContext _) => Results.Json(new { custom = ex.Message }, statusCode: 409));
                exceptions.Render<CustomErrorsController.RenderedByBodyException>((ex, ctx) => new ErrorBody("body:" + ex.Message, "custom_body", ctx.TraceIdentifier));
                exceptions.Renderable<CustomErrorsController.RenderedByAliasException>((CustomErrorsController.RenderedByAliasException ex, HttpContext _) => Results.Text("alias:" + ex.Message, statusCode: 400));
                exceptions.RespondUsing((IResult response, Exception ex, HttpContext ctx) =>
                {
                    ctx.Response.Headers["X-Error-Type"] = ex.GetType().Name;
                    if (response is IStatusCodeHttpResult statusResult && statusResult.StatusCode is { } code)
                        ctx.Response.Headers["X-Error-Status"] = code.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    return ex is CustomErrorsController.ReplaceResponseException
                        ? Results.Json(new { replaced = true }, statusCode: 419)
                        : response;
                });
            },
        });
        using var api = await app.StartClientAsync();

        using var byResult = await api.GetPathAsync("/v1/custom-errors/render-result");
        Assert.Equal(HttpStatusCode.Conflict, byResult.StatusCode);
        Assert.Equal("from-result", (await TestApi.ReadAsync(byResult))["custom"]?.GetValue<string>());
        Assert.Equal(nameof(CustomErrorsController.RenderedByResultException), byResult.Headers.GetValues("X-Error-Type").Single());

        using var byBody = await api.GetPathAsync("/v1/custom-errors/render-body");
        Assert.Equal(HttpStatusCode.InternalServerError, byBody.StatusCode);
        Assert.Equal("500", byBody.Headers.GetValues("X-Error-Status").Single());
        Assert.Equal("body:from-body", (await TestApi.ReadAsync(byBody))["message"]?.GetValue<string>());

        using var byAlias = await api.GetPathAsync("/v1/custom-errors/render-alias");
        Assert.Equal(HttpStatusCode.BadRequest, byAlias.StatusCode);
        Assert.Equal("alias:from-alias", await byAlias.Content.ReadAsStringAsync(TestApi.Cancellation));

        using var selfText = await api.GetPathAsync("/v1/custom-errors/self-text");
        Assert.Equal(HttpStatusCode.InternalServerError, selfText.StatusCode);
        Assert.Equal("plain-self", await selfText.Content.ReadAsStringAsync(TestApi.Cancellation));

        using var selfObject = await api.GetPathAsync("/v1/custom-errors/self-object");
        Assert.Equal(HttpStatusCode.InternalServerError, selfObject.StatusCode);
        Assert.Equal("obj-self", (await TestApi.ReadAsync(selfObject))["detail"]?.GetValue<string>());

        using var replaced = await api.GetPathAsync("/v1/custom-errors/replace");
        Assert.Equal((HttpStatusCode)419, replaced.StatusCode);
        Assert.True((await TestApi.ReadAsync(replaced))["replaced"]?.GetValue<bool>());
    }

    [Fact]
    public async Task ShouldRenderJsonWhenControlsJsonPlainTextAndToonResponses()
    {
        await using var app = TestApi.Create(new ApplicationBuilderOptions
        {
            Services = WithController(),
            Exceptions = exceptions =>
            {
                exceptions.ShouldRenderJsonWhen((HttpContext ctx, Exception _) =>
                    ctx.Request.Path.StartsWithSegments("/v1/custom-errors/force-json", StringComparison.Ordinal));
            },
        });
        using var api = await app.StartClientAsync();

        using var forcedRequest = new HttpRequestMessage(HttpMethod.Get, "/v1/custom-errors/force-json");
        forcedRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/toon"));
        using var forcedResponse = await api.SendAsync(forcedRequest, TestApi.Cancellation);
        Assert.Equal("application/json; charset=utf-8", forcedResponse.Content.Headers.ContentType?.ToString());

        using var plainResponse = await api.GetPathAsync("/v1/custom-errors/teapot");
        Assert.Equal("text/plain; charset=utf-8", plainResponse.Content.Headers.ContentType?.ToString());
        Assert.Equal("Short and stout.", await plainResponse.Content.ReadAsStringAsync(TestApi.Cancellation));

        using var headRequest = new HttpRequestMessage(HttpMethod.Head, "/v1/custom-errors/teapot");
        using var headResponse = await api.SendAsync(headRequest, TestApi.Cancellation);
        Assert.Equal("text/plain; charset=utf-8", headResponse.Content.Headers.ContentType?.ToString());

        using var toonRequest = new HttpRequestMessage(HttpMethod.Get, "/v1/custom-errors/teapot");
        toonRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/toon"));
        using var toonResponse = await api.SendAsync(toonRequest, TestApi.Cancellation);
        Assert.Equal("text/toon; charset=utf-8", toonResponse.Content.Headers.ContentType?.ToString());
    }

    [Fact]
    public async Task ExceptionHandlerControlsHttpReportingLevelsStopDontReportAndDirectFallback()
    {
        var sink = new CapturingSink();
        using var logs = new LevelLogCapture();
        await using var app = TestApi.Create(new ApplicationBuilderOptions
        {
            Services = services =>
            {
                WithController()(services);
                services.AddSingleton<IExceptionReportSink>(sink);
                services.AddSingleton<ILoggerProvider>(logs);
            },
            Exceptions = exceptions =>
            {
                exceptions.DontReport<CustomErrorsController.SuppressedServerException>();
                exceptions.Report<CustomErrorsController.StoppedServerException>(_ => { }).Stop();
                exceptions.Level<CustomErrorsController.WarningServerException>(LogLevel.Warning);
                exceptions.Context(() => new Dictionary<string, object?> { ["service"] = "api" });
            },
        });
        using var api = await app.StartClientAsync();

        using (await api.GetPathAsync("/v1/custom-errors/suppressed"))
        using (await api.GetPathAsync("/v1/custom-errors/stopped"))
        {
            Assert.Empty(sink.Entries);
            Assert.DoesNotContain(logs.Entries, entry => entry.Message.Contains("HTTP 500", StringComparison.Ordinal));
        }

        using (await api.GetPathAsync("/v1/custom-errors/warning"))
        {
            var captured = Assert.Single(sink.Entries);
            Assert.Equal(LogLevel.Warning, captured.Level);
            Assert.Equal("api", captured.Context["service"]);
            Assert.Contains(logs.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("HTTP 500", StringComparison.Ordinal));
        }

        var handler = app.Service<IApplicationExceptionHandler>();
        await handler.ReportAsync(new InvalidOperationException("direct-call"), TestApi.Cancellation);
        Assert.Contains(logs.Entries, entry => entry.Message.Contains("direct-call", StringComparison.Ordinal));

        var disabledConfig = new ExceptionConfiguration().Level<FormatException>(LogLevel.Debug);
        await app.Service<IExceptionReportSink>().ReportAsync(
            new FormatException("too-low"),
            new ExceptionHandler(disabledConfig).GetLogLevel(new FormatException("too-low")),
            new Dictionary<string, object?>(),
            TestApi.Cancellation);
        Assert.DoesNotContain(logs.Entries, entry => entry.Message.Contains("too-low", StringComparison.Ordinal));
    }

    [Fact]
    public void HttpExtensionsHandleNonHttpContextSafely()
    {
        var config = new ExceptionConfiguration();
        ExceptionConfigurationHttpExtensions.Render<InvalidOperationException>(config, (InvalidOperationException _, HttpContext _) => Results.Ok());
        ExceptionConfigurationHttpExtensions.Render<ArgumentException>(config, (ArgumentException _, HttpContext _) => new ErrorBody("m", "c", "r"));
        ExceptionConfigurationHttpExtensions.Renderable<FormatException>(config, (FormatException _, HttpContext _) => Results.Ok());
        ExceptionConfigurationHttpExtensions.ShouldRenderJsonWhen(config, (HttpContext _, Exception _) => true);
        config.RespondUsing((IResult result, Exception _, HttpContext _) => Results.Ok(result));

        var handler = new ExceptionHandler(config);
        Assert.Null(handler.Render(new InvalidOperationException(), "not-http"));
        Assert.Null(handler.Render(new ArgumentException(), "not-http"));
        Assert.Null(handler.Render(new FormatException(), "not-http"));
        Assert.False(handler.ShouldRenderJson("not-http", new InvalidOperationException()));
        Assert.Equal("raw", handler.CustomizeResponse("raw", new InvalidOperationException(), "not-http"));
        Assert.Equal("raw", handler.CustomizeResponse("raw", new InvalidOperationException(), new DefaultHttpContext()));
    }

    private static Action<IServiceCollection> WithController() => services =>
    {
        services.AddTransient(_ => new CustomErrorsController());
        TestRoutes.Controllers(typeof(CustomErrorsController))(services);
    };

    private sealed class CapturingSink : IExceptionReportSink
    {
        public ConcurrentQueue<(Exception Exception, LogLevel Level, IReadOnlyDictionary<string, object?> Context)> Entries { get; } = new();

        public Task ReportAsync(
            Exception exception,
            LogLevel level,
            IReadOnlyDictionary<string, object?> context,
            CancellationToken cancellationToken = default)
        {
            Entries.Enqueue((exception, level, context));
            return Task.CompletedTask;
        }
    }

    private sealed class LevelLogCapture : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;

        public void Dispose() { }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
                Entries.Enqueue((logLevel, formatter(state, exception)));
        }
    }
}
