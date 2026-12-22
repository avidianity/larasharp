# Telemetry

`Larasharp.Telemetry` manages the OpenTelemetry SDK pipeline for traces, metrics, and lazy OTLP log exporting.
`Larasharp.Logging` stays decoupled from OpenTelemetry SDK packages and accepts any `ILogger` through `OpenTelemetryLogDriver`.

## Configuration

Set `OTEL_ENABLED=true` to export traces and metrics to `OTEL_EXPORTER_OTLP_ENDPOINT`.
Set `LOG_CHANNEL=otel` (or include `otel` in `LOG_STACK`) to route structured application logs through `TelemetryProvider.Logger`.
When `OTEL_ENABLED=false`, traces and metrics are disabled and the OTLP log exporter initializes lazily only if `TelemetryProvider.Logger` is accessed.

## Built-in subscriptions

When enabled, `TelemetryProvider` subscribes to these sources and meters automatically:

- Traces: `Larasharp`, `Larasharp.*`, `Microsoft.AspNetCore`, and `System.Net.Http`.
- Metrics: `Larasharp`, `Larasharp.*` (including `Larasharp.Http` and `Larasharp.Queue`), `Microsoft.AspNetCore.Hosting`, `Microsoft.AspNetCore.Routing`, and `System.Net.Http`.

Exported signals attach `service.name` from `APP_NAME`, `deployment.environment.name` from `APP_ENV`, and `service.version`.

## Customizing telemetry

Register a `TelemetrySettings` singleton before `TelemetryServiceProvider` runs to add application sources, meters, resource attributes, OTLP headers, protocol selection (`Grpc` or `HttpProtobuf`), or a custom `ServiceVersion`.

```csharp
services.AddSingleton(new TelemetrySettings { ServiceVersion = "2.4.1" }
    .AddSource("Billing.Traces")
    .AddMeter("Billing.Metrics")
    .AddResourceAttribute("service.namespace", "commerce")
    .AddHeader("Authorization", "Bearer ..."));
```

Call `telemetry.ForceFlush()` to flush buffered spans and metrics on demand, or let `TelemetryServiceProvider.StopAsync` flush during host shutdown.
