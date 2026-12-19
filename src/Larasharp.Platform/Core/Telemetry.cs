using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace Larasharp.Platform.Core;

public sealed class Telemetry : IDisposable
{
    private readonly ILoggerFactory factory;
    private readonly TracerProvider? traces;
    private readonly MeterProvider? metrics;

    public Telemetry(TelemetryOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        void Configure(OtlpExporterOptions exporter)
        {
            exporter.Endpoint = options.Endpoint;
            exporter.Protocol = OtlpExportProtocol.Grpc;
        }

        factory = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace)
            .AddOpenTelemetry(logging => logging.AddOtlpExporter(Configure)));
        Logger = factory.CreateLogger("Larasharp");
        if (options.Enabled)
        {
            traces = Sdk.CreateTracerProviderBuilder().AddSource("Larasharp", "Microsoft.AspNetCore")
                .AddOtlpExporter(Configure).Build();
            metrics = Sdk.CreateMeterProviderBuilder().AddMeter("Larasharp", "Larasharp.Http", "Microsoft.AspNetCore.Hosting")
                .AddOtlpExporter(Configure).Build();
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
