# Logging

Resolve `Log` in the current scope or use the application's scoped log service.
`LogOptions` owns the logging settings (`LOG_*`), and `config/LoggingConfig.cs` can override them with `SettingsStore.Change<LogOptions>`.

> Breaking change: `logging.*` and `services.slack.webhook_url` are no longer seeded into `IConfigRepository`.
> Read `LogOptions` from dependency injection and customize it with `SettingsStore.Change<LogOptions>`.

The default stack writes daily JSON files under `storage/logs`.
Choose a channel with `LOG_CHANNEL` or call `log.Channel("single")` for a particular event.

```csharp
log.ShareContext("operation", "import");
await log.With("batch", "42").InfoAsync("import.started", cancellationToken);
await log.Channel("single").WarningAsync("import.delayed", cancellationToken);
await log.Stack("single", "audit").ErrorAsync("import.failed", exception, cancellationToken);
```

Use stable event names containing ASCII letters, digits, dots, underscores and hyphens.
Only attach trusted diagnostic values.
Never include private payloads or raw credentials.

## Failed console commands

A hosted command writes unexpected exceptions and stack traces to the configured log channel before it exits.
Look for `console.failed` in the application log.
With `LOG_CHANNEL=daily`, the log is under `storage/logs`.
With `LOG_CHANNEL=stderr`, the log and the short command error both appear on standard error.
Exception details can contain secrets, so restrict access to the configured log destination.

Before a host exists, the console shows exception types and stack frames without the exception messages.
It creates no fallback log file.
Errors marked safe for display show only their message.

## Built-in channels

- `daily` rotates files on the first write after UTC midnight and keeps `LOG_DAILY_DAYS` days.
- `single` appends to one application log file.
- `stdout` and `stderr` write JSON lines to the corresponding process streams.
- `opentelemetry` and `otel` export logs to `OTEL_EXPORTER_OTLP_ENDPOINT` over OTLP.
  Set `OTEL_ENABLED=true` to also export traces and metrics; see [telemetry](telemetry.md).
- `slack` sends the severity and event name to a Slack incoming webhook.
  The webhook receives no context, request details or actor identifiers.
- `null` discards events.
- `stack` sends each accepted event to the comma-separated channels in `LOG_STACK`.
  A stack cannot include itself or repeat a channel.
  All eligible destinations run even when another fails.
  Delivery errors propagate to the caller.

## Slack alerts

Create a Slack incoming webhook and store the private URL in `LOG_SLACK_WEBHOOK_URL`.
Use an HTTPS webhook hosted by Slack.
Enable the following settings only after supplying the webhook.

```dotenv
LOG_CHANNEL=stack
LOG_STACK=daily,slack
LOG_LEVEL=info
LOG_SLACK_LEVEL=error
```

The stack threshold applies before each channel threshold.
Each channel inherits `LOG_LEVEL` unless you specify `LOG_<CHANNEL>_LEVEL`.
An error reaches both destinations in this example.
An informational event reaches only the daily file.
Keep the webhook secret and remember that Slack delivery adds network latency to the caller.
Slack webhook requests never produce `System.Net.Http` spans, because the webhook path is the credential.

## Custom destinations

Import `Larasharp.Framework.Logging.Contracts` for the interface and `Larasharp.Framework.Logging` for the event record.

Implement `ILogDriver.WriteAsync(LogEntry, CancellationToken)`.
Register a thread-safe singleton with `services.AddLogDriver<AuditDriver>("audit")` (or `services.AddKeyedSingleton<ILogDriver, AuditDriver>("audit")`).
Select it via `LOG_CHANNEL`, `LOG_STACK`, `log.Channel("audit")`, or `log.Stack("daily", "audit")`.
Build on-demand channels at runtime without `.env` entries using `log.Build(driver, level)`, `log.BuildSingle(path, level)`, or `log.BuildDaily(directory, retentionDays, level)`.
Observe emitted entries with `log.Listen(...)`, `services.AddLogListener<TListener>()`, or `services.AddLogListener(handler)`.
Set an optional `LOG_AUDIT_LEVEL` threshold in `.env`; otherwise custom channels inherit `LOG_LEVEL`.
Startup resolves only the active `LOG_CHANNEL` (and `LOG_STACK` members when `LOG_CHANNEL=stack`).
Use `LogEntry.Json` for the formatted record.

## Context lifetime

`log.Channel("single").WithContext("operation", "import")` also affects later lookups of `single` within that scope.
Use `log.With("key", value)`, `log.With(dictionary)`, or `log.WriteAsync(severity, eventName, dictionary, ct)` to attach per-call context without mutating the channel.
Call `WithoutContext("operation")` to remove one key, `WithoutContext("a", "b")` for multiple keys, or `WithoutContext()` to clear local context on that channel.
Use `ShareContext`, `SharedContext()`, and `FlushSharedContext()` for fields shared across all channels in the scope.
Pass an `Exception` to `ErrorAsync`, `CriticalAsync`, or `WriteAsync` to attach its `ExceptionType` without leaking raw payloads.
The log mailer uses the active application scope in requests and jobs.
Outside a bound application scope it creates a temporary scope for the send.

## Live tailing (`pail`)

Run `pail` to tail the active single or daily log file.
Filter live output with `--level=error`, `--filter=order`, and `--user=alice`.
