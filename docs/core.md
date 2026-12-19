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

Create a fresh `Clock` and `Log` for each operation.
Bind the six driver interfaces and those objects with `NamedServices` and call `ServiceScope.RunAsync(services, action)`.
Use an application type alias for the six interface types in `ServiceScope.Current<...>()`.
Scope exit invalidates captured bindings and restores the previous scope.
The caller owns driver disposal and must await all work before leaving the scope.
Inject other dependencies through constructors.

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
