# Telemetry

`Larasharp.Telemetry` manages the OpenTelemetry SDK pipeline for traces, metrics, and lazy OTLP log exporting.
`Larasharp.Logging` stays decoupled from OpenTelemetry SDK packages and accepts any `ILogger` through `OpenTelemetryLogDriver`.
Every framework subsystem emits spans and metrics using only the built-in .NET `System.Diagnostics.ActivitySource` and `System.Diagnostics.Metrics.Meter` APIs without adding OpenTelemetry package dependencies.

## Configuration

Install `Larasharp.Telemetry` for traces, metrics or either log channel (`otel` and `opentelemetry`).
Set `OTEL_ENABLED=true` to export traces and metrics to `OTEL_EXPORTER_OTLP_ENDPOINT`.
`TelemetryOptions` owns these settings and validates them at startup; override them in code with `SettingsStore.Change<TelemetryOptions>`.

> Read `TelemetryOptions` from dependency injection and customize it with `SettingsStore.Change<TelemetryOptions>`.

Set `LOG_CHANNEL=otel` (or include `otel` in `LOG_STACK`) to route structured application logs through `TelemetryProvider.Logger`.
When `OTEL_ENABLED=false`, traces and metrics are disabled and the OTLP log exporter initializes lazily only if `TelemetryProvider.Logger` is accessed.

## Built-in subscriptions

When enabled, `TelemetryProvider` subscribes to these sources and meters automatically:

- Traces: `Microsoft.AspNetCore`, `System.Net.Http`, and the names that the installed packages register.
- Metrics: `Microsoft.AspNetCore.Hosting`, `Microsoft.AspNetCore.Routing`, `Microsoft.AspNetCore.Server.Kestrel`, `Microsoft.AspNetCore.Diagnostics`, `Microsoft.AspNetCore.RateLimiting`, `Microsoft.Extensions.Caching.Memory`, `System.Net.Http`, `System.Runtime`, and the names that the installed packages register.

Each package registers its own names with its service provider, so an application collects only what it installs.
The packages of the framework register the names under [Framework instrumentation](#framework-instrumentation).
`Larasharp.Database.Postgres` also registers `Npgsql`, and `Larasharp.Filesystem.Azure` registers `Azure.Core.Http` and `Azure.Storage.Blobs.*`.

A package registers the name of its `ActivitySource` and its `Meter` in `Register`:

```csharp
public void Register(IServiceCollection services) => services.AddTelemetrySource("Acme.Billing");
```

One name covers traces and metrics, and a `*` in the name stands for any text.
The call needs only `Larasharp.Foundation`, and without `Larasharp.Telemetry` nothing listens to the source.
A `TelemetryProvider` that code builds itself collects the names that its `sources` parameter gives.

Exported signals attach `service.name` from `APP_NAME`, `deployment.environment.name` from `APP_ENV`, and `service.version`.

## Framework instrumentation

Each core subsystem emits spans and metrics under its `Larasharp.*` namespace:

- `Larasharp.Http`: HTTP denial counter `http.server.denials`.
- `Larasharp.Queue`: Producer and consumer spans (`queue.publish`, `queue.process`), plus `queue.jobs.queued`, `queue.jobs.processed`, `queue.jobs.failed`, `queue.jobs.released`, and `queue.job.duration`.
- `Larasharp.Cache`: Client spans (`cache.*`) around `CacheStore` operations, plus `cache.hits`, `cache.misses`, `cache.writes`, and `cache.deletes`.
- `Larasharp.Database`: Client spans (`db.*`) around `SqlCommandExecutor` operations (recording parameter counts only and never parameter values), plus `db.client.queries` and `db.client.operation.duration`.
- `Larasharp.Scheduling`: Internal spans (`schedule.task`) per scheduled run, plus `scheduling.tasks.executed`, `scheduling.tasks.failed`, `scheduling.tasks.skipped`, and `scheduling.task.duration`.
- `Larasharp.Mail`: Client spans (`mail.send`) around mail delivery, plus `mail.sent`, `mail.failed`, and `mail.duration`.
- `Larasharp.Notifications`: Internal spans (`notification.send`) around channel dispatch, plus `notifications.sent` and `notifications.failed`.
- `Larasharp.Events`: Internal spans (`event.dispatch`) around event delivery, plus `events.dispatched` and `events.listener.failed`.
- `Larasharp.Encryption`: Internal spans (`encryption.encrypt`, `encryption.decrypt`) around `Encrypter` operations (recording operation and cipher only and never plaintext, ciphertext, or keys), plus `encryption.operations` and `encryption.errors`.
- `Larasharp.Broadcasting`: Producer spans (`broadcast <event>`) around driver dispatches, plus `broadcast.events`, `broadcast.errors`, `broadcast.duration`, and `broadcast.connections`.
- `Larasharp.Hashing`: Internal spans (`hash.*`) around password hashing operations (recording operation and driver names only and never passwords or hashes), plus `hashing.operations` and `hashing.duration`.
- `Larasharp.Authentication`: Internal spans (`auth.*`) around authentication guard operations (recording guard and operation names only and never tokens, secrets, or passwords), plus `auth.attempts`, `auth.failures`, `auth.tokens.issued`, and `auth.tokens.revoked`.
- `Larasharp.Authentication.Jwt`: Internal spans (`jwt.*`) around JWT validation operations (recording algorithm and operation names only and never tokens or keys), plus `jwt.tokens.created`, `jwt.tokens.validated`, and `jwt.tokens.rejected`.
- `Larasharp.Filesystem`: Client spans (`filesystem.*`) around `StorageDisk` operations, plus `filesystem.operations` and `filesystem.errors`.
- `Larasharp.Redis`: Client spans (`redis <COMMAND>`) around `RedisConnection` commands, plus `redis.commands`, `redis.errors`, and `redis.duration`.
- `Larasharp.Console`: Internal spans (`console.command`) around `ConsoleCommandRunner` and `CommandRegistry` executions, plus `console.commands.executed`, `console.commands.failed`, and `console.command.duration`.
- `Larasharp.Process`: Client spans (`process.execute`) around external process executions (recording executable name and exit code only and never command arguments, environment variables, or standard input), plus `process.executions`, `process.failures`, and `process.duration`.
- `Larasharp.Mcp`: Internal spans (`mcp.<method>`) around MCP calls (recording server, method and primitive names and the outcome only and never arguments, results or resource URIs), plus `mcp.requests` and `mcp.request.duration`.
- `Larasharp.Tenancy`: Internal spans (`tenancy.switch`) when code runs in another tenant within a trace, without the baggage and the tags of the outer tenant.
- `Larasharp.Context`: Internal spans (`context.scope`) around isolated context scopes, plus `context.dehydrates` and `context.hydrates` counters (recording only presence flags and never keys or values).

## Queue trace propagation

`JobPayload` carries optional W3C `TraceParent` and `TraceState` properties that serialize only when present for backward compatibility with older payloads.
When a job is packaged and pushed onto a connection, `QueueManager` starts a `Producer` span on `Larasharp.Queue` and records the active W3C trace context on the payload.
When a worker or sync driver runs the job, `JobRunner` parses `TraceParent` and `TraceState` with `ActivityContext.TryParse` and starts a `Consumer` span parented to the dispatch context so distributed traces stay linked across asynchronous queue boundaries.
The commands `serve`, unbounded `queue:work` and `schedule:work` record command metrics without opening a span for the entire run.
A worker with `--once`, `--stop-when-empty`, a positive `--max-jobs` or a positive `--max-time` retains its command span.
A job without a trace parent and a scheduled task each start a new root trace.
A job dispatched by a scheduled task continues the trace of that task.

## Customizing telemetry

Register a `TelemetrySettings` singleton before `TelemetryServiceProvider` runs to add application sources, meters, resource attributes, OTLP headers, protocol selection (`Grpc` or `HttpProtobuf`), or a custom `ServiceVersion`.
With `HttpProtobuf`, set the endpoint to the collector base URL, such as `http://collector:4318`, and Larasharp appends `/v1/traces`, `/v1/metrics` and `/v1/logs` per signal unless the path already ends in one of them.

```csharp
services.AddSingleton(new TelemetrySettings { ServiceVersion = "2.4.1" }
    .AddSource("Billing.Traces")
    .AddMeter("Billing.Metrics")
    .AddResourceAttribute("service.namespace", "commerce")
    .AddHeader("Authorization", "Bearer ..."));
```

Call `telemetry.ForceFlush()` to flush buffered spans and metrics on demand, or let `TelemetryServiceProvider.StopAsync` flush during host shutdown.
