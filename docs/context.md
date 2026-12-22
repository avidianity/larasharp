# Context

`Larasharp.Context` provides execution-scoped structured context backed by `AsyncLocal` state with zero external NuGet dependencies.
Each asynchronous execution flow, HTTP request, and queued job maintains isolated visible and hidden context that never leaks across concurrent or sequential boundaries.

## Registration

Register `ContextServiceProvider` during bootstrap (already included in `Providers.Register`), then inject `IContextRepository` or access `ServiceScope.Services.Context` inside a bound scope.

```csharp
using Larasharp.Framework.Context.Contracts;

public sealed class BillingService(IContextRepository context)
{
    public void TrackInvoice(string invoiceId, string tenantId)
    {
        context
            .Add("tenant_id", tenantId)
            .AddIf("invoice_id", invoiceId)
            .Push("breadcrumbs", "billing.track")
            .Increment("invoice_operations");
    }
}
```

`IContextRepository` is registered as a singleton because its state lives in `AsyncLocal` storage per async execution flow.

## Visible context

Visible context stores diagnostic metadata that automatically merges into structured log entries.

- `Add(key, value)` and `Add(values)` set or overwrite visible keys.
- `AddIf(key, value)` sets a key only when it does not already exist.
- `Push(key, values...)`, `Pop(key)`, and `StackContains(key, value)` manage ordered stacks stored under a key.
- `Increment(key, amount = 1)` and `Decrement(key, amount = 1)` update integer counters and return the updated value.
- `Get(key, defaultValue)` and `Get<T>(key, defaultValue)` read values with typed conversion.
- `Only(keys...)`, `Except(keys...)`, `Pull(key, defaultValue)`, `Has(key)`, `Missing(key)`, `Forget(keys...)`, `All()`, and `IsEmpty()` inspect and prune visible keys.

## Hidden context

Hidden context mirrors the visible API (`AddHidden`, `AddHiddenIf`, `PushHidden`, `PopHidden`, `HiddenStackContains`, `GetHidden`, `OnlyHidden`, `ExceptHidden`, `PullHidden`, `HasHidden`, `MissingHidden`, `ForgetHidden`, `AllHidden`, `IsHiddenEmpty`).
Hidden entries are never merged into structured log output automatically.
Hidden entries still propagate inside `ContextSnapshot` across queued jobs so internal metadata such as correlation tokens or tenant routing keys remain available to background workers without appearing in logs.

## Scopes and conditionals

Use `ScopeAsync` to run an asynchronous callback inside a temporary child snapshot that restores the previous context on exit, even when the callback throws.

```csharp
var result = await context.ScopeAsync(
    async () =>
    {
        context.Add("step", "charge");
        return await gateway.ChargeAsync(cancellationToken);
    },
    data: new Dictionary<string, object?> { ["provider"] = "stripe" },
    hidden: new Dictionary<string, object?> { ["idempotency_seed"] = seed });
```

Use `When(condition, onTrue, onFalse)` for conditional updates and `Flush()` to clear both visible and hidden entries in the current async execution flow.

## Dehydration and hydration

`Dehydrate()` captures visible and hidden context into a JSON-serializable `ContextSnapshot` using `JsonElement` values so primitive types, stacks, and nested objects round-trip cleanly.
Register `Dehydrating(callback)` hooks to augment or strip keys on an isolated snapshot copy before serialization without mutating the live execution context.
`Hydrate(snapshot)` restores visible and hidden state into the current async flow and invokes registered `Hydrated(callback)` hooks.

## Framework integrations

### Logging

`Larasharp.Logging` accepts an optional `IContextRepository` and automatically merges visible entries from `All()` into every structured log entry's `Context` object.
Explicit per-log fields passed through `WithContext`, `With`, or `WriteAsync` always take precedence over ambient visible context.
Sensitive keys and `Secret` values remain redacted as `***`, and hidden context from `AllHidden()` is never logged.

### Queue

When a job is packaged for dispatch, `Larasharp.Queue` dehydrates non-empty context into `JobPayload.Context` (omitted from JSON when null or empty for backward compatibility).
When `JobRunner` executes a job on either `SyncQueueDriver` or an asynchronous worker driver, it wraps execution in an isolated `ScopeAsync`, flushes any ambient state, and hydrates `payload.Context` so visible and hidden context propagate into the job and never leak to subsequent jobs.

### HTTP

`HttpKernel.UseHttpFramework` registers `ContextMiddleware` via `UseLarasharpContext()` so every HTTP request begins with a fresh isolated context scope and discards its state when the request completes.

## Telemetry

`Larasharp.Context` emits `System.Diagnostics` spans and metrics under the `Larasharp.Context` source and meter:

- Spans: `context.scope` with `context.operation`.
- Metrics: `context.dehydrates` and `context.hydrates` tagged with `context.has_visible` and `context.has_hidden`.
- Context keys and values are never recorded in spans or metrics.
