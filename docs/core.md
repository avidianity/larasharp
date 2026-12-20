# Core integration

Run `env:init` and replace the sample password before using PostgreSQL.
Use mode `0600` on Unix or grant only the owning Windows account access.
Keep the containing directory private.
Load `ApplicationOptions.Load(path)` before starting the server.
The loader reads one file without exporting values or expanding process variables.
Use `config.Display` for command output.
Call `config.Database.Password.Reveal()` only when building the database connection.
The sample groups keys by origin and has no shared secrets.

## Requests and jobs

Inject scoped services through controller constructors or action parameters marked with `[FromServices]`.
The container shares one clock and creates a fresh log for each scope.
Use `ServiceScope.Services` for typed access within a bound request, console command or job.
Scope exit invalidates captured bindings and restores the previous scope.
Await all work before leaving a scope and let the host dispose the services it owns.

Construct `Access` with the authenticated `Actor` or an explicit `SystemActor`, grant source and known permissions.
Call `DemandAsync(permission, resource, policy, cancellationToken)` before accessing a resource.
Both actors require grants and a matching policy.
Use `Setting<T>` to declare a name, default and permitted values.
Validate values when loading or changing them.

## Diagnostics

Own one disposable `TelemetryProvider(config.Telemetry)` and one disposable `LogFiles("storage/logs", clock)` per process.
Pass `telemetry.Logger` and the current `LogContext` to each request logger.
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
Use the application name `Larasharp` for custom activity sources and meters.
Dispose telemetry on shutdown to flush pending exports.
