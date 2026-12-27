using Larasharp.Framework.Configuration;
using Larasharp.Framework.Support;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using System.Runtime.ExceptionServices;

namespace Larasharp.Framework.Telemetry;

public sealed class TelemetryProvider : IDisposable
{
    private readonly Lock gate = new();
    private const string TracesSignal = "traces";
    private const string MetricsSignal = "metrics";
    private const string LogsSignal = "logs";
    private readonly Func<string, Action<OtlpExporterOptions>> configureExporter;
    private readonly ResourceBuilder resource;
    private readonly List<IDisposable> providers = [];
    private (OpenTelemetrySdk Sdk, ILogger Logger)? otlpLogs;
    private bool disposed;

    public TelemetryProvider(TelemetryOptions options)
        : this(options, "Larasharp", null, null, null, null, null)
    {
    }

    public TelemetryProvider(
        TelemetryOptions options,
        string serviceName,
        string? environment = null,
        string? serviceVersion = null,
        TelemetrySettings? settings = null,
        IEnumerable<TelemetrySource>? sources = null)
        : this(options, serviceName, environment, serviceVersion, settings, sources, null)
    {
    }

    internal TelemetryProvider(TelemetryOptions options, Action<OtlpExporterOptions>? configure)
        : this(options, "Larasharp", null, null, null, null, configure)
    {
    }

    internal TelemetryProvider(
        TelemetryOptions options,
        string serviceName,
        string? environment,
        string? serviceVersion,
        TelemetrySettings? settings,
        IEnumerable<TelemetrySource>? sources,
        Action<OtlpExporterOptions>? configure)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        var formattedHeaders = settings?.FormatHeaders();
        var protocol = settings?.Protocol ?? OtlpExportProtocol.Grpc;
        configureExporter = signal => exporter =>
        {
            exporter.Endpoint = ResolveEndpoint(options.Endpoint, protocol, signal);
            exporter.Protocol = protocol;
            if (formattedHeaders is not null)
                exporter.Headers = formattedHeaders;
            configure?.Invoke(exporter);
        };
        resource = CreateResource(serviceName, environment, settings?.ServiceVersion ?? serviceVersion, settings);
        try
        {
            if (options.Enabled)
            {
                string[] names = [.. (sources ?? []).Select(static source => source.Name).Distinct(StringComparer.Ordinal)];
                providers.Add(BuildTracerProvider(resource, names, settings, configureExporter(TracesSignal)));
                providers.Add(BuildMeterProvider(resource, names, settings, configureExporter(MetricsSignal)));
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public ILogger Logger
    {
        get
        {
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                otlpLogs ??= CreateLogs(resource, configureExporter(LogsSignal));
                return otlpLogs.Value.Logger;
            }
        }
    }

    public bool ForceFlush(int timeoutMilliseconds = 5000)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(timeoutMilliseconds);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return FlushLocked(timeoutMilliseconds);
        }
    }

    internal bool TryForceFlush(int timeoutMilliseconds = 5000)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(timeoutMilliseconds);
        lock (gate)
            return !disposed && FlushLocked(timeoutMilliseconds);
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
            var sdk = otlpLogs?.Sdk;
            otlpLogs = null;
            var resources = new List<IDisposable?>(providers.Count + 1);
            for (var i = providers.Count - 1; i >= 0; i--)
                resources.Add(providers[i]);
            resources.Add(sdk);
            DisposeAll(resources);
        }
    }

    private bool FlushLocked(int timeoutMilliseconds)
    {
        var flushed = true;
        foreach (var provider in providers)
        {
            if (provider is TracerProvider tracer)
                flushed &= tracer.ForceFlush(timeoutMilliseconds);
            else if (provider is MeterProvider meter)
                flushed &= meter.ForceFlush(timeoutMilliseconds);
        }
        if (otlpLogs is { Sdk.LoggerProvider: { } loggerProvider })
            flushed &= loggerProvider.ForceFlush(timeoutMilliseconds);
        return flushed;
    }

    /// <summary>
    /// Resolves the exporter endpoint for one signal. The OTLP exporter appends <c>/v1/{signal}</c> only to endpoints
    /// read from environment variables, so a programmatic HTTP/protobuf base URL needs the signal path added here.
    /// </summary>
    internal static Uri ResolveEndpoint(Uri endpoint, OtlpExportProtocol protocol, string signal)
    {
        if (protocol != OtlpExportProtocol.HttpProtobuf)
            return endpoint;

        var path = endpoint.AbsolutePath.TrimEnd('/');
        if (path.EndsWith($"/v1/{TracesSignal}", StringComparison.Ordinal)
            || path.EndsWith($"/v1/{MetricsSignal}", StringComparison.Ordinal)
            || path.EndsWith($"/v1/{LogsSignal}", StringComparison.Ordinal))
            return endpoint;

        return new UriBuilder(endpoint) { Path = $"{path}/v1/{signal}" }.Uri;
    }

    internal static void DisposeAll(IEnumerable<IDisposable?> resources)
    {
        List<Exception>? errors = null;
        foreach (var item in resources)
        {
            if (item is null)
                continue;
            try
            {
                item.Dispose();
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                (errors ??= []).Add(error);
            }
        }
        if (errors is [var single])
            ExceptionDispatchInfo.Throw(single);
        if (errors is { Count: > 1 })
            throw new AggregateException(errors);
    }

    private static TracerProvider BuildTracerProvider(
        ResourceBuilder resource,
        string[] names,
        TelemetrySettings? settings,
        Action<OtlpExporterOptions> configure)
    {
        var builder = Sdk.CreateTracerProviderBuilder()
            .SetResourceBuilder(resource)
            .AddSource("Microsoft.AspNetCore", "System.Net.Http")
            .AddSource(names);
        if (settings is not null)
        {
            foreach (var source in settings.Sources)
                builder.AddSource(source);
        }
        return builder.AddProcessor(_ => new SuppressedActivityProcessor()).AddOtlpExporter(configure).Build();
    }

    private static MeterProvider BuildMeterProvider(
        ResourceBuilder resource,
        string[] names,
        TelemetrySettings? settings,
        Action<OtlpExporterOptions> configure)
    {
        var builder = Sdk.CreateMeterProviderBuilder()
            .SetResourceBuilder(resource)
            .AddMeter(
                "Microsoft.AspNetCore.Hosting",
                "Microsoft.AspNetCore.Routing",
                "Microsoft.AspNetCore.Server.Kestrel",
                "Microsoft.AspNetCore.Diagnostics",
                "Microsoft.AspNetCore.RateLimiting",
                "Microsoft.Extensions.Caching.Memory",
                "System.Net.Http",
                "System.Runtime")
            .AddMeter(names);
        if (settings is not null)
        {
            foreach (var meter in settings.Meters)
                builder.AddMeter(meter);
        }
        return builder.AddOtlpExporter(configure).Build();
    }

    private static ResourceBuilder CreateResource(
        string serviceName,
        string? environment,
        string? serviceVersion,
        TelemetrySettings? settings)
    {
        var builder = ResourceBuilder.CreateDefault().AddService(serviceName, serviceVersion: serviceVersion);
        if (!string.IsNullOrWhiteSpace(environment))
            builder.AddAttributes([new KeyValuePair<string, object>("deployment.environment.name", environment)]);
        if (settings is { ResourceAttributes.Count: > 0 })
            builder.AddAttributes(settings.ResourceAttributes);
        return builder;
    }

    private static (OpenTelemetrySdk Sdk, ILogger Logger) CreateLogs(
        ResourceBuilder resource, Action<OtlpExporterOptions> configure)
    {
        var sdk = OpenTelemetrySdk.Create(builder =>
        {
            builder.Services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace));
            builder.WithLogging(
                logging => logging.SetResourceBuilder(resource).AddOtlpExporter(configure),
                options =>
                {
                    options.IncludeFormattedMessage = true;
                    options.IncludeScopes = true;
                });
        });
        return (sdk, sdk.GetLoggerFactory().CreateLogger("Larasharp"));
    }
}
