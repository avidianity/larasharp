# Logging

Resolve `Log` in the current scope or use the application's scoped log service.
The default stack writes daily JSON files under `storage/logs`.
Choose a channel with `LOG_CHANNEL` or call `log.Channel("single")` for a particular event.

```csharp
log.ShareContext("operation", "import");
await log.WriteAsync(Severity.Info, "import.started", cancellationToken);
await log.Channel("single").WriteAsync(Severity.Warning, "import.delayed", cancellationToken);
```

Use stable event names containing ASCII letters, digits, dots, underscores and hyphens.
Only attach trusted diagnostic values.
Never include private payloads or raw credentials.

## Built-in channels

- `daily` rotates files on the first write after UTC midnight and keeps `LOG_DAILY_DAYS` days.
- `single` appends to one application log file.
- `stdout` and `stderr` write JSON lines to the corresponding process streams.
- `opentelemetry` and `otel` export logs to `OTEL_EXPORTER_OTLP_ENDPOINT` over OTLP gRPC.
  Set `OTEL_ENABLED=true` to also export traces and metrics.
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

## Custom destinations

Import `Larasharp.Framework.Logging.Contracts` for the interface and `Larasharp.Framework.Logging` for the event record.

Implement `ILogDriver.WriteAsync(LogEntry, CancellationToken)`.
Register a thread-safe singleton in an application provider with `services.AddKeyedSingleton<ILogDriver, AuditDriver>("audit")`.
Choose the name in `LOG_CHANNEL` or `LOG_STACK`.
The host resolves configured destinations at startup.
Use `LogEntry.Json` for the formatted record.

## Context lifetime

`log.Channel("single").WithContext("operation", "import")` also affects later lookups of `single` within that scope.
Other channels keep their own context.
Use `ShareContext` for fields that belong on all channels.
The log mailer uses the active application scope in requests and jobs.
Outside a bound application scope it creates a temporary scope for the send.
