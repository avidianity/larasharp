using Larasharp.Framework.Configuration;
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
    private readonly Action<OtlpExporterOptions> configureExporter;
    private readonly ResourceBuilder resource;
    private readonly List<IDisposable> providers = [];
    private (ILoggerFactory Factory, ILogger Logger)? otlpLogs;
    private bool disposed;

    public TelemetryProvider(TelemetryOptions options)
        : this(options, "Larasharp", null, null, null)
    {
    }

    public TelemetryProvider(TelemetryOptions options, string serviceName, string? environment = null, string? serviceVersion = null)
        : this(options, serviceName, environment, serviceVersion, null)
    {
    }

    internal TelemetryProvider(TelemetryOptions options, Action<OtlpExporterOptions>? configure)
        : this(options, "Larasharp", null, null, configure)
    {
    }

    internal TelemetryProvider(
        TelemetryOptions options,
        string serviceName,
        string? environment,
        string? serviceVersion,
        Action<OtlpExporterOptions>? configure)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        configureExporter = exporter =>
        {
            exporter.Endpoint = options.Endpoint;
            exporter.Protocol = OtlpExportProtocol.Grpc;
            configure?.Invoke(exporter);
        };
        resource = CreateResource(serviceName, environment, serviceVersion);
        try
        {
            if (options.Enabled)
            {
                providers.Add(Sdk.CreateTracerProviderBuilder()
                    .SetResourceBuilder(resource)
                    .AddSource("Larasharp", "Microsoft.AspNetCore")
                    .AddOtlpExporter(configureExporter)
                    .Build());
                providers.Add(Sdk.CreateMeterProviderBuilder()
                    .SetResourceBuilder(resource)
                    .AddMeter("Larasharp", "Larasharp.Http", "Microsoft.AspNetCore.Hosting")
                    .AddOtlpExporter(configureExporter)
                    .Build());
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
                otlpLogs ??= CreateLogs(resource, configureExporter);
                return otlpLogs.Value.Logger;
            }
        }
    }

    public void Dispose()
    {
        ILoggerFactory? factory;
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
            factory = otlpLogs?.Factory;
            otlpLogs = null;
        }
        var resources = new List<IDisposable?>(providers.Count + 1);
        for (var i = providers.Count - 1; i >= 0; i--)
            resources.Add(providers[i]);
        resources.Add(factory);
        DisposeAll(resources);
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

    private static ResourceBuilder CreateResource(string serviceName, string? environment, string? serviceVersion)
    {
        var builder = ResourceBuilder.CreateDefault().AddService(serviceName, serviceVersion: serviceVersion);
        if (!string.IsNullOrWhiteSpace(environment))
            builder.AddAttributes([new KeyValuePair<string, object>("deployment.environment.name", environment)]);
        return builder;
    }

    private static (ILoggerFactory Factory, ILogger Logger) CreateLogs(
        ResourceBuilder resource, Action<OtlpExporterOptions> configure)
    {
        var factory = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace)
            .AddOpenTelemetry(logging => logging.SetResourceBuilder(resource).AddOtlpExporter(configure)));
        return (factory, factory.CreateLogger("Larasharp"));
    }
}
