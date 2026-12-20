using Larasharp.Framework.Configuration;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace Larasharp.Framework.Telemetry;

public sealed class TelemetryProvider : IDisposable
{
    private readonly ILoggerFactory factory;
    private readonly TracerProvider? traces;
    private readonly MeterProvider? metrics;

    public TelemetryProvider(TelemetryOptions options)
        : this(options, null)
    {
    }

    internal TelemetryProvider(TelemetryOptions options, Action<OtlpExporterOptions>? configure)
    {
        ArgumentNullException.ThrowIfNull(options);
        void Configure(OtlpExporterOptions exporter)
        {
            exporter.Endpoint = options.Endpoint;
            exporter.Protocol = OtlpExportProtocol.Grpc;
            configure?.Invoke(exporter);
        }

        void ConfigureLogging(OpenTelemetryLoggerOptions logging) => logging.AddOtlpExporter(Configure);

        factory = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace)
            .AddOpenTelemetry(ConfigureLogging));
        try
        {
            Logger = factory.CreateLogger("Larasharp");
            if (options.Enabled)
            {
                traces = Sdk.CreateTracerProviderBuilder().AddSource("Larasharp", "Microsoft.AspNetCore")
                    .AddOtlpExporter(Configure).Build();
                metrics = Sdk.CreateMeterProviderBuilder().AddMeter("Larasharp", "Larasharp.Http", "Microsoft.AspNetCore.Hosting")
                    .AddOtlpExporter(Configure).Build();
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public ILogger Logger { get; }

    public void Dispose()
    {
        metrics?.Dispose();
        traces?.Dispose();
        factory.Dispose();
    }
}
