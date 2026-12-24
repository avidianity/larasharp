# Core integration

Run `env:init` and replace the sample password before using PostgreSQL.
Use mode `0600` on Unix or grant only the owning Windows account access.
Keep the containing directory private.
Load `ApplicationOptions.Load(path)` before starting the server.
Customize domain settings in `config/*.cs` (`AppConfig`, `AuthConfig`, `CacheConfig`, `DatabaseConfig`, `FilesystemsConfig`, `LoggingConfig`, `MailConfig`, `OpenApiConfig`, `QueueConfig`, `ServicesConfig`) via `ApplicationDefinition.WithConfig(...)` in `bootstrap/Application.cs`.
Run `config:publish` to publish optional config files (`broadcasting`, `encryption`, `hashing`, `telemetry`) and `lang:publish` to publish default English message files into `lang/en/`.
The loader reads one file without exporting values or expanding process variables.
Use `config.Display` for command output.
Call `config.Database.Password.Reveal()` only when building the database connection.
The sample groups keys by origin and has no shared secrets.

## Requests and jobs

Inject scoped services through controller constructors or action parameters marked with `[FromServices]`.
The container shares one clock and creates a fresh log for each scope.
Use `ServiceScope.Services` for typed access within a bound request, console command or job.
With [tenancy](tenancy.md), its cache, files, queue and `Database.Connection()` belong to the current tenant, and `Database.CentralConnection()` is the central database.
Scope exit invalidates captured bindings and restores the previous scope.
Await all work before leaving a scope and let the host dispose the services it owns.

See [authorization](authorization.md) for gates, cohesive `ResourcePolicy<T>` classes, `[UsePolicy]`, guest handling, `[Can]` filters, and custom denial responses.
Register keyed policies with `services.AddPolicy<Document, ReadDocument>("read")` or multi-action policies with `services.AddResourcePolicy<Document, DocumentPolicy>()`.
The HTTP kernel translates `AuthorizationException` and `Access.DemandAsync` denials to 403, 404, or the configured HTTP status code.
Unrelated `UnauthorizedAccessException` failures remain server errors.
Use `Setting<T>` to declare a name, default and permitted values.
Validate values when loading or changing them.

## Frozen time

See [support](support.md) for `Clock`, `EntityId<T>`, `LegacyId<T>`, `Money`, `Secret`, `Str`, `Number`, `Url`, `Timebox`, and `Lottery`.
Call `clock.Freeze(instant)` before creating test timers.
Use `clock.Advance(duration)` to complete delays and run periodic callbacks due through the new instant.
Use `clock.GetTimestamp()` and `clock.GetElapsedTime(start)` for durations that follow the frozen clock.
Changing the wall clock with `Freeze` preserves elapsed time.
Pass the same clock to delays and cancellation sources.
`clock.Resume()` moves pending timers back to real time.
Existing real-time timers keep running when the clock freezes.

## Diagnostics

The logging and telemetry providers own the file writer and exporter.
Resolve `Log` in a request or command scope.
See [logging](logging.md) for channel registration and configuration.
Use stable event names such as `order.created` and only trusted diagnostic identifiers in context.
Never pass request bodies, raw credentials or headers.
Use `Secret` for sensitive values.
Use `ShareContext` across channels and `WithContext` on a single logger.
Set `LOG_STACK=daily,stderr` for multiple destinations.
The stack threshold applies before each destination threshold.
Daily files rotate at UTC midnight on first write.
Run `await files.PailAsync(Console.Out, cancellationToken)` to follow the current daily file until cancellation.

The `otel` channel exports logs over OTLP gRPC.
Set `OTEL_ENABLED=true` to also export traces and metrics.
See [telemetry](telemetry.md) for subscribed sources, meters, `TelemetrySettings`, and flushing.
Use the application name `Larasharp` for custom activity sources and meters.
Dispose telemetry on shutdown to flush pending exports.
