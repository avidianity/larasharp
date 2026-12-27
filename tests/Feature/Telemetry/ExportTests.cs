using Larasharp.App.Bootstrap;
using Larasharp.Framework.Logging;
using Larasharp.Framework.Logging.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Support;
using Larasharp.Framework.Telemetry;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Sockets;
using Xunit;

namespace Larasharp.Tests.Feature.Telemetry;

public sealed class ExportTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExportIncludesDenialWithStatusOnlyWhenEnabled(bool enabled)
    {
        var packets = new ConcurrentQueue<byte[]>();
        var logs = new ConcurrentQueue<byte[]>();
        var traces = new ConcurrentQueue<byte[]>();
        await using var collector = BuildCollector(packets, logs, traces);
        await collector.StartAsync(TestApi.Cancellation);
        await using var app = TestApi.Create();
        using (var telemetry = new TelemetryProvider(
            new TelemetryOptions(enabled, new Uri(collector.Urls.Single())),
            "billing-api",
            "production",
            "2.4.1",
            sources: [new TelemetrySource("Larasharp.Http")]))
        {
            var driver = new OpenTelemetryLogDriver(telemetry.Logger);
            foreach (var level in Enum.GetValues<Severity>())
                await driver.WriteAsync(new LogEntry(DateTimeOffset.UnixEpoch, level, "probe", "collector-probe"), TestApi.Cancellation);
            using var client = await app.StartClientAsync();
            using var response = await client.GetPathAsync("/v1/test-failures/403");
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        Assert.Contains(logs, packet => packet.AsSpan().IndexOf("collector-probe"u8) >= 0);
        Assert.Contains(logs, HasServiceResource);
        if (enabled)
        {
            Assert.Contains(packets, HasForbiddenDenial);
            Assert.Contains(packets, HasServiceResource);
            Assert.NotEmpty(traces);
            Assert.Contains(traces, HasServiceResource);
        }
        else
        {
            Assert.Empty(packets);
            Assert.Empty(traces);
        }
    }

    [Fact]
    public async Task BootAsyncHonorsCancellationToken()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await using var services = new ServiceCollection().BuildServiceProvider();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            new TelemetryServiceProvider().BootAsync(services, cancelled.Token));
    }

    [Fact]
    public void PartialConstructorFailureDisposesCreatedProvidersAndRethrows()
    {
        var calls = 0;
        var options = new TelemetryOptions(true, new Uri("http://127.0.0.1:4317"));
        Assert.Throws<InvalidOperationException>(() => new TelemetryProvider(options, _ =>
        {
            if (++calls == 2)
                throw new InvalidOperationException("trace exporter failed");
        }));
        Assert.Equal(2, calls);
    }

    [Fact]
    public void DisabledTelemetryDoesNotInitializeOtlpLogExporterUntilRequested()
    {
        var calls = 0;
        var options = new TelemetryOptions(false, new Uri("http://127.0.0.1:4317"));
        using (var telemetry = new TelemetryProvider(options, _ => calls++))
        {
            Assert.Equal(0, calls);
        }
        Assert.Equal(0, calls);

        using (var telemetry = new TelemetryProvider(options, _ => calls++))
        {
            Assert.Equal(0, calls);
            Assert.NotNull(telemetry.Logger);
            Assert.Equal(1, calls);
        }

        using var defaults = new TelemetryProvider(options);
        Assert.NotNull(defaults.Logger);
    }

    [Fact]
    public void LoggerAfterDisposeThrowsAndDisposeIsIdempotent()
    {
        var options = new TelemetryOptions(false, new Uri("http://127.0.0.1:4317"));
        Assert.Throws<ArgumentException>(() => new TelemetryProvider(options, " "));

        var telemetry = new TelemetryProvider(options);
        Assert.NotNull(telemetry.Logger);
        telemetry.Dispose();
        telemetry.Dispose();
        Assert.Throws<ObjectDisposedException>(() => telemetry.Logger);
    }

    [Fact]
    public void DisposeAllDisposesRemainingResourcesWhenEarlierDisposeThrows()
    {
        var thirdDisposed = false;
        var single = Assert.Throws<InvalidOperationException>(() => TelemetryProvider.DisposeAll(
        [
            null,
            new ThrowingDisposable(() => throw new InvalidOperationException("first")),
            new ThrowingDisposable(() => thirdDisposed = true),
        ]));
        Assert.Equal("first", single.Message);
        Assert.True(thirdDisposed);

        thirdDisposed = false;
        var aggregate = Assert.Throws<AggregateException>(() => TelemetryProvider.DisposeAll(
        [
            new ThrowingDisposable(() => throw new InvalidOperationException("first")),
            new ThrowingDisposable(() => throw new ArgumentException("second")),
            new ThrowingDisposable(() => thirdDisposed = true),
        ]));
        Assert.Equal(2, aggregate.InnerExceptions.Count);
        Assert.IsType<InvalidOperationException>(aggregate.InnerExceptions[0]);
        Assert.IsType<ArgumentException>(aggregate.InnerExceptions[1]);
        Assert.True(thirdDisposed);
    }

    [Fact]
    public async Task TelemetryServiceProviderWiresApplicationServiceAndEnvironment()
    {
        var logs = new ConcurrentQueue<byte[]>();
        await using var collector = BuildCollector(new ConcurrentQueue<byte[]>(), logs, new ConcurrentQueue<byte[]>());
        await collector.StartAsync(TestApi.Cancellation);
        using var fixture = new Fixture();
        var content = (await File.ReadAllTextAsync(fixture.PathName, TestApi.Cancellation))
            .Replace("APP_NAME=Larasharp", "APP_NAME=orders-api", StringComparison.Ordinal)
            .Replace("APP_ENV=local", "APP_ENV=testing", StringComparison.Ordinal)
            .Replace("OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4317", $"OTEL_EXPORTER_OTLP_ENDPOINT={collector.Urls.Single()}", StringComparison.Ordinal);
        await File.WriteAllTextAsync(fixture.PathName, content, TestApi.Cancellation);
        var options = ApplicationOptions.Load(fixture.PathName);
        var collection = new ServiceCollection();
        new ConfigurationServiceProvider(options).Register(collection);
        var module = new TelemetryServiceProvider();
        module.Register(collection);
        await using (var provider = collection.BuildServiceProvider())
        {
            await module.BootAsync(provider, TestApi.Cancellation);
            var telemetry = provider.GetRequiredService<TelemetryProvider>();
            var driver = new OpenTelemetryLogDriver(telemetry.Logger);
            await driver.WriteAsync(new LogEntry(DateTimeOffset.UnixEpoch, Severity.Info, "probe", "service-wired"), TestApi.Cancellation);
        }

        Assert.Contains(logs, packet =>
            packet.AsSpan().IndexOf("orders-api"u8) >= 0 &&
            packet.AsSpan().IndexOf("testing"u8) >= 0 &&
            packet.AsSpan().IndexOf("service-wired"u8) >= 0);
    }

    [Fact]
    public async Task ExportsQueueMetricsCustomSignalsHeadersAndSupportsForceFlush()
    {
        var packets = new ConcurrentQueue<byte[]>();
        var logs = new ConcurrentQueue<byte[]>();
        var traces = new ConcurrentQueue<byte[]>();
        var capturedHeaders = new ConcurrentQueue<string>();
        await using var collector = BuildCollector(packets, logs, traces, capturedHeaders);
        await collector.StartAsync(TestApi.Cancellation);

        var settings = new TelemetrySettings { ServiceVersion = "4.5.6" }
            .AddSource("Custom.Telemetry.Source")
            .AddMeter("Custom.Telemetry.Meter")
            .AddResourceAttribute("service.namespace", "commerce")
            .AddHeader("x-api-key", "secret-token==");

        using var telemetry = new TelemetryProvider(
            new TelemetryOptions(true, new Uri(collector.Urls.Single())),
            "checkout-api",
            "staging",
            "0.0.1",
            settings,
            [new TelemetrySource("Larasharp.Queue")]);

        using var source = new ActivitySource("Custom.Telemetry.Source");
        using (var activity = source.StartActivity("checkout.process"))
            activity?.SetTag("order.id", "ord-1");

        using var queueMeter = new Meter("Larasharp.Queue");
        queueMeter.CreateCounter<long>("queue.jobs.queued").Add(1);

        using var customMeter = new Meter("Custom.Telemetry.Meter");
        customMeter.CreateCounter<long>("custom.orders.created").Add(1);

        Assert.True(telemetry.ForceFlush());
        Assert.Throws<ArgumentOutOfRangeException>(() => telemetry.ForceFlush(-1));

        Assert.Contains(traces, packet =>
            packet.AsSpan().IndexOf("checkout.process"u8) >= 0 &&
            packet.AsSpan().IndexOf("4.5.6"u8) >= 0 &&
            packet.AsSpan().IndexOf("commerce"u8) >= 0);
        Assert.Contains(packets, packet => packet.AsSpan().IndexOf("queue.jobs.queued"u8) >= 0);
        Assert.Contains(packets, packet => packet.AsSpan().IndexOf("custom.orders.created"u8) >= 0);
        Assert.Contains(capturedHeaders, value => value == "secret-token==");

        telemetry.Dispose();
        Assert.Throws<ObjectDisposedException>(() => telemetry.ForceFlush());

        using var disabled = new TelemetryProvider(new TelemetryOptions(false, new Uri(collector.Urls.Single())));
        Assert.True(disabled.ForceFlush());
    }

    [Fact]
    public async Task ExportsBuiltInNativeSourcesAndMeters()
    {
        var packets = new ConcurrentQueue<byte[]>();
        var logs = new ConcurrentQueue<byte[]>();
        var traces = new ConcurrentQueue<byte[]>();
        await using var collector = BuildCollector(packets, logs, traces);
        await collector.StartAsync(TestApi.Cancellation);

        var services = new ServiceCollection();
        new PostgresDatabaseServiceProvider().Register(services);
        new AzureFilesystemServiceProvider().Register(services);
        using var telemetry = new TelemetryProvider(
            new TelemetryOptions(true, new Uri(collector.Urls.Single())),
            "native-probe",
            "testing",
            "1.0.0",
            sources: services.Select(static service => service.ImplementationInstance).OfType<TelemetrySource>());

        (string Source, string Operation)[] traceChecks =
        [
            ("Npgsql", "npgsql.query"),
            ("Azure.Core.Http", "azure.http.request"),
            ("Azure.Storage.Blobs.BlobContainerClient", "azure.blob.upload"),
        ];
        foreach (var (sourceName, operation) in traceChecks)
        {
            using var source = new ActivitySource(sourceName);
            using var span = source.StartActivity(operation);
            span?.SetTag("probe.source", sourceName);
        }

        (string MeterName, string Metric)[] metricChecks =
        [
            ("Npgsql", "db.client.connections.usage"),
            ("Microsoft.Extensions.Caching.Memory", "cache.memory.requests"),
            ("Microsoft.AspNetCore.Server.Kestrel", "kestrel.active_connections"),
            ("Microsoft.AspNetCore.Diagnostics", "aspnetcore.diagnostics.exceptions"),
            ("Microsoft.AspNetCore.RateLimiting", "aspnetcore.rate_limiting.requests"),
            ("System.Runtime", "dotnet.gc.collections"),
        ];
        foreach (var (meterName, metric) in metricChecks)
        {
            using var meter = new Meter(meterName);
            meter.CreateCounter<long>(metric).Add(1);
        }

        Assert.True(telemetry.ForceFlush());

        foreach (var (_, operation) in traceChecks)
        {
            var expected = System.Text.Encoding.UTF8.GetBytes(operation);
            Assert.Contains(traces, packet => packet.AsSpan().IndexOf(expected) >= 0);
        }
        foreach (var (_, metric) in metricChecks)
        {
            var expected = System.Text.Encoding.UTF8.GetBytes(metric);
            Assert.Contains(packets, packet => packet.AsSpan().IndexOf(expected) >= 0);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("/")]
    [InlineData("/otlp")]
    [InlineData("/otlp/")]
    public async Task HttpProtobufExportPostsEachSignalToItsOwnPath(string basePath)
    {
        ArgumentNullException.ThrowIfNull(basePath);
        var paths = new ConcurrentQueue<string>();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
        await using var collector = builder.Build();
        collector.Run(async context =>
        {
            paths.Enqueue(context.Request.Path.Value ?? "");
            await context.Request.Body.CopyToAsync(Stream.Null, context.RequestAborted).ConfigureAwait(false);
            context.Response.StatusCode = StatusCodes.Status200OK;
        });
        await collector.StartAsync(TestApi.Cancellation);
        var endpoint = new Uri(collector.Urls.Single().TrimEnd('/') + basePath);
        var settings = new TelemetrySettings { Protocol = OpenTelemetry.Exporter.OtlpExportProtocol.HttpProtobuf };

        using (var telemetry = new TelemetryProvider(new TelemetryOptions(true, endpoint), "http-probe", settings: settings, sources: [new TelemetrySource("Larasharp.HttpProbe")]))
        {
            using var source = new ActivitySource("Larasharp.HttpProbe");
            using (source.StartActivity("http.probe"))
            {
            }

            using var meter = new Meter("Larasharp.HttpProbe");
            meter.CreateCounter<long>("http.probe.count").Add(1);
            var driver = new OpenTelemetryLogDriver(telemetry.Logger);
            await driver.WriteAsync(new LogEntry(DateTimeOffset.UnixEpoch, Severity.Info, "probe", "http-probe"), TestApi.Cancellation);
            Assert.True(telemetry.ForceFlush());
        }

        var prefix = basePath.TrimEnd('/');
        Assert.Contains($"{prefix}/v1/traces", paths);
        Assert.Contains($"{prefix}/v1/metrics", paths);
        Assert.Contains($"{prefix}/v1/logs", paths);
        Assert.All(paths, path => Assert.Matches("/v1/(traces|metrics|logs)$", path));
    }

    [Fact]
    public async Task SlackWebhookRequestsNeverExportTheWebhookPathInSpans()
    {
        const string token = "slack-webhook-token-8f1c2d";
        var packets = new ConcurrentQueue<byte[]>();
        var logs = new ConcurrentQueue<byte[]>();
        var traces = new ConcurrentQueue<byte[]>();
        await using var collector = BuildCollector(packets, logs, traces);
        await collector.StartAsync(TestApi.Cancellation);

        // A raw TCP responder stands in for Slack so no in-process server span can carry the webhook path.
        var (port, received) = StartSlackResponder();
        var closedPort = ReserveClosedPort();

        using (var telemetry = new TelemetryProvider(new TelemetryOptions(true, new Uri(collector.Urls.Single())), "slack-probe"))
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            var driver = new SlackLogDriver(client, new Secret($"http://127.0.0.1:{port}/services/T000/B000/{token}"));
            await driver.WriteAsync(new LogEntry(DateTimeOffset.UnixEpoch, Severity.Error, "probe", "slack-probe"), TestApi.Cancellation);

            // Any other outgoing request still produces an exported System.Net.Http span with its full URL.
            await Assert.ThrowsAsync<HttpRequestException>(() =>
                client.GetAsync(new Uri($"http://127.0.0.1:{closedPort}/control/visible-path"), TestApi.Cancellation));
            Assert.True(telemetry.ForceFlush());
        }

        Assert.Equal($"/services/T000/B000/{token}", await received.WaitAsync(TestApi.Cancellation));
        Assert.Contains(traces, packet => packet.AsSpan().IndexOf("/control/visible-path"u8) >= 0);
        var secret = System.Text.Encoding.UTF8.GetBytes(token);
        Assert.DoesNotContain(traces, packet => packet.AsSpan().IndexOf(secret) >= 0);
        Assert.DoesNotContain(packets, packet => packet.AsSpan().IndexOf(secret) >= 0);
        Assert.DoesNotContain(logs, packet => packet.AsSpan().IndexOf(secret) >= 0);
    }

    [Theory]
    [InlineData("queue:work", new[] { "queue:work", "--stop-when-empty" })]
    [InlineData("schedule:run", new[] { "schedule:run" })]
    public async Task ConsoleKernelExportsOuterConsoleSpanAndMetricsForFrameworkCommands(string command, string[] args)
    {
        var packets = new ConcurrentQueue<byte[]>();
        var logs = new ConcurrentQueue<byte[]>();
        var traces = new ConcurrentQueue<byte[]>();
        await using var collector = BuildCollector(packets, logs, traces);
        await collector.StartAsync(TestApi.Cancellation);

        using var invocation = new Activity("test.console");
        var consoleSpans = new ConcurrentQueue<Activity>();
        long executedCount = 0;
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = static source => source.Name == "Larasharp.Console",
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (activity.TraceId == invocation.TraceId && activity.DisplayName == $"console.command {command}")
                    consoleSpans.Enqueue(activity);
            },
        };
        ActivitySource.AddActivityListener(activityListener);
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == "Larasharp.Console" && instrument.Name == "console.commands.executed")
                listener.EnableMeasurementEvents(instrument);
        };
        meterListener.SetMeasurementEventCallback<long>((_, measurement, tags, _) =>
        {
            if (Activity.Current?.TraceId != invocation.TraceId)
                return;
            foreach (var tag in tags)
            {
                if (tag.Key == "console.command" && Equals(tag.Value, command))
                    Interlocked.Add(ref executedCount, measurement);
            }
        });
        meterListener.Start();

        using var fixture = new Fixture();
        var root = Path.GetDirectoryName(fixture.PathName)!;
        var content = (await File.ReadAllTextAsync(fixture.PathName, TestApi.Cancellation))
            .Replace("OTEL_ENABLED=false", "OTEL_ENABLED=true", StringComparison.Ordinal)
            .Replace("OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4317", $"OTEL_EXPORTER_OTLP_ENDPOINT={collector.Urls.Single()}", StringComparison.Ordinal);
        await File.WriteAllTextAsync(fixture.PathName, content, TestApi.Cancellation);

        var kernel = Application.Configure().CreateConsole(root);
        using var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        using var error = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        // A different command invocation can finish while these process-wide listeners are active.
        using var other = new ActivitySource("Larasharp.Console");
        other.StartActivity($"console.command {command}")?.Dispose();
        invocation.Start();
        var exitCode = await kernel.RunAsync(args, output, error, input: null, TestApi.Cancellation);
        Assert.Equal(0, exitCode);

        Assert.Single(consoleSpans);
        Assert.Equal(1, Interlocked.Read(ref executedCount));

        var spanName = System.Text.Encoding.UTF8.GetBytes($"console.command {command}");
        Assert.Contains(traces, packet => packet.AsSpan().IndexOf(spanName) >= 0);
        Assert.Contains(packets, packet => packet.AsSpan().IndexOf("console.commands.executed"u8) >= 0);
        Assert.Contains(packets, packet => packet.AsSpan().IndexOf("console.command.duration"u8) >= 0);
    }

    [Fact]
    public void QueuedJobsAndScheduledTasksDoNotInheritConsoleCommandSpan()
    {
        using var listener = new ActivityListener
        {
            ShouldListenTo = static source => source.Name is "Larasharp.Console" or "Larasharp.Queue" or "Larasharp.Scheduling",
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(listener);

        var payloadWithoutTrace = new Larasharp.Framework.Queue.JobPayload
        {
            Id = Guid.NewGuid(),
            Job = "sample-job",
            Data = "{}",
            Attempts = 1,
        };
        using var dispatchSource = new ActivitySource("Larasharp.Queue");
        ActivityContext dispatchContext;
        Larasharp.Framework.Queue.JobPayload payloadWithTrace;
        using (var dispatch = dispatchSource.StartActivity("queue.publish default", ActivityKind.Producer, parentContext: default))
        {
            Assert.NotNull(dispatch);
            dispatchContext = dispatch.Context;
            payloadWithTrace = Larasharp.Framework.Queue.QueueTelemetry.WithTraceContext(payloadWithoutTrace, dispatch);
        }

        using var consoleSource = new ActivitySource("Larasharp.Console");
        ActivityContext consoleContext;
        using (var console = consoleSource.StartActivity("console.command queue:work", ActivityKind.Internal, parentContext: default))
        {
            Assert.NotNull(console);
            consoleContext = console.Context;

            using var untracedProcess = Larasharp.Framework.Queue.QueueTelemetry.StartProcess("database", payloadWithoutTrace);
            Assert.NotNull(untracedProcess);
            Assert.Equal(default, untracedProcess.ParentSpanId);
            Assert.NotEqual(consoleContext.TraceId, untracedProcess.TraceId);

            using var tracedProcess = Larasharp.Framework.Queue.QueueTelemetry.StartProcess("database", payloadWithTrace);
            Assert.NotNull(tracedProcess);
            Assert.Equal(dispatchContext.TraceId, tracedProcess.TraceId);
            Assert.Equal(dispatchContext.SpanId, tracedProcess.ParentSpanId);
            Assert.NotEqual(consoleContext.TraceId, tracedProcess.TraceId);

            using var scheduled = Larasharp.Framework.Scheduling.SchedulingTelemetry.StartTask("heartbeat", "* * * * *", DateTimeOffset.UtcNow);
            Assert.NotNull(scheduled);
            Assert.Equal(default, scheduled.ParentSpanId);
            Assert.NotEqual(consoleContext.TraceId, scheduled.TraceId);
        }
    }

    private static int ReserveClosedPort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    private static (int Port, Task<string> Path) StartSlackResponder()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return (((IPEndPoint)listener.LocalEndpoint).Port, RespondOkOnceAsync(listener));
    }

    private static async Task<string> RespondOkOnceAsync(TcpListener listener)
    {
        using var owned = listener;
        using var connection = await listener.AcceptTcpClientAsync(TestApi.Cancellation).ConfigureAwait(false);
        var stream = connection.GetStream();
        using var reader = new StreamReader(stream, System.Text.Encoding.ASCII, leaveOpen: true);
        var requestLine = await reader.ReadLineAsync(TestApi.Cancellation).ConfigureAwait(false) ?? "";
        var contentLength = 0;
        string? header;
        while (!string.IsNullOrEmpty(header = await reader.ReadLineAsync(TestApi.Cancellation).ConfigureAwait(false)))
        {
            if (header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                contentLength = int.Parse(header["Content-Length:".Length..].Trim(), System.Globalization.CultureInfo.InvariantCulture);
        }
        await reader.ReadBlockAsync(new char[contentLength], TestApi.Cancellation).ConfigureAwait(false);
        await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok"u8.ToArray(), TestApi.Cancellation).ConfigureAwait(false);
        return requestLine.Split(' ')[1];
    }

    private static WebApplication BuildCollector(
        ConcurrentQueue<byte[]> packets,
        ConcurrentQueue<byte[]> logs,
        ConcurrentQueue<byte[]> traces,
        ConcurrentQueue<string>? capturedHeaders = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0,
            listen => listen.Protocols = HttpProtocols.Http2));
        var collector = builder.Build();
        collector.Run(context => ReceiveAsync(context, packets, logs, traces, capturedHeaders));
        return collector;
    }

    private static bool HasServiceResource(byte[] packet) =>
        packet.AsSpan().IndexOf("billing-api"u8) >= 0 &&
        packet.AsSpan().IndexOf("production"u8) >= 0 &&
        packet.AsSpan().IndexOf("2.4.1"u8) >= 0;

    private sealed class ThrowingDisposable(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }

    private static bool HasForbiddenDenial(byte[] packet)
    {
        // OTLP Sum data points encode integer attributes as AnyValue.int_value.
        var metric = packet.AsSpan().IndexOf("http.server.denials"u8);
        ReadOnlySpan<byte> forbidden = [.. "status"u8, 0x12, 0x03, 0x18, 0x93, 0x03];
        return metric >= 0 && packet.AsSpan(metric).IndexOf(forbidden) >= 0;
    }

    private static async Task ReceiveAsync(
        HttpContext context,
        ConcurrentQueue<byte[]> packets,
        ConcurrentQueue<byte[]> logs,
        ConcurrentQueue<byte[]> traces,
        ConcurrentQueue<string>? capturedHeaders)
    {
        if (capturedHeaders is not null && context.Request.Headers.TryGetValue("x-api-key", out var apiKey))
            capturedHeaders.Enqueue(apiKey.ToString());
        using var body = new MemoryStream();
        await context.Request.Body.CopyToAsync(body, context.RequestAborted).ConfigureAwait(false);
        if (context.Request.Path.Value?.EndsWith(".MetricsService/Export", StringComparison.Ordinal) == true)
            packets.Enqueue(body.ToArray());
        if (context.Request.Path.Value?.EndsWith(".LogsService/Export", StringComparison.Ordinal) == true)
            logs.Enqueue(body.ToArray());
        if (context.Request.Path.Value?.EndsWith(".TraceService/Export", StringComparison.Ordinal) == true)
            traces.Enqueue(body.ToArray());
        context.Response.ContentType = "application/grpc";
        context.Response.DeclareTrailer("grpc-status");
        await context.Response.Body.WriteAsync(new byte[5], context.RequestAborted).ConfigureAwait(false);
        context.Response.AppendTrailer("grpc-status", "0");
    }
}
