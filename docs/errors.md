# Error Handling

Larasharp centralizes exception reporting, mapping, context enrichment, throttling, and response rendering in `IApplicationExceptionHandler`.
Configure application rules in `bootstrap/Exceptions.cs` or through `ApplicationBuilderOptions.Exceptions`.

## Configuration

Register reporting callbacks, ignored types, log levels, mappers, and custom renderers in `bootstrap/Exceptions.cs`.

```csharp
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Http.Exceptions;

namespace Larasharp.App.Bootstrap;

internal static class Exceptions
{
    internal static void Configure(ExceptionConfiguration exceptions)
    {
        exceptions.DontReportDuplicates();
        exceptions.Context(() => new Dictionary<string, object?> { ["service"] = "api" });
        exceptions.Map<OrderMissingException, HttpException>(ex => HttpException.NotFound(ex.Message));
        exceptions.Level<TimeoutException>(LogLevel.Warning);
        exceptions.Throttle(ex => ex is TimeoutException ? ExceptionThrottle.PerMinute(10) : null);
    }
}
```

Multiple `Action<ExceptionConfiguration>` registrations compose in order when `FoundationServiceProvider` builds `ExceptionConfiguration`.

## Reporting exceptions

Register typed callbacks with `Report<TException>` or `Reportable<TException>`.
By default, reporting continues to later callbacks and default logging.
Chain `.Stop()` or return `false` from `Reportable<TException>` to stop propagation and skip default logging.

```csharp
exceptions.Report<PaymentException>(async (ex, cancellationToken) =>
{
    await alerts.NotifyAsync(ex, cancellationToken);
}).Stop();
```

Custom exception classes can implement `IReportableException` to handle their own reporting.
Return `true` from `ReportAsync` to stop further callbacks and default logging, or `false` to continue.

## Ignoring exceptions and deduplication

Exclude exception types with `DontReport<TException>()`, `Ignore<TException>()`, or the `[DontReport]` attribute on an exception class.
Re-enable reporting for a base or derived type with `StopIgnoring<TException>()`.
Call `DontReportDuplicates()` to report each exception object instance at most once, even when rethrown or mapped.

## Throttling reports

Register one or more throttle selectors with `Throttle(Func<Exception, ExceptionThrottle?>)`.
Use `ExceptionThrottle.FromLottery(...)` or `ExceptionThrottle.Odds(chances, outOf)` for probabilistic sampling.
Use `ExceptionThrottle.PerMinute(maxAttempts)`, `ExceptionThrottle.PerHour(maxAttempts)`, or `ExceptionThrottle.PerWindow(maxAttempts, window)` for fixed-window rate limits, and chain `.By(key)` to partition buckets.
With the [tenancy](tenancy.md) package, every tenant has its own buckets.

## Log levels, context, and sinks

Override default `LogLevel.Error` severity per exception type with `Level<TException>(LogLevel)`.
Attach global diagnostic metadata with `Context(...)`, and implement `IHasExceptionContext` on custom exceptions to add per-exception fields.
Configured applications write default reports to the active [log channel](logging.md).
HTTP reports retain the per-scope reporting window and include the route, status, error code and request ID.
Register additional `IExceptionReportSink` implementations in DI to send reports to other systems.
Without any sinks, a standalone `ExceptionHandler` uses `ILogger<ExceptionHandler>`.

## Mapping and HTTP rendering

Transform domain exceptions into HTTP or framework exceptions before reporting and rendering with `Map<TSource, TTarget>(...)`.
Custom exceptions can implement `IHttpException` to provide a `StatusCode` and optional `Headers`, or implement `IRenderableException` to return a custom response directly.
Use the HTTP helper extensions in `Larasharp.Framework.Http.Exceptions` to register typed renderers and response hooks:

- `Render<TException>((ex, httpContext) => ...)` and `Renderable<TException>(...)` return an `IResult` or `ErrorBody`.
- `ShouldRenderJsonWhen((httpContext, ex) => ...)` controls JSON versus plain-text rendering while preserving TOON content negotiation when not overridden.
- `RespondUsing((result, ex, httpContext) => ...)` inspects or replaces the rendered HTTP response before execution.

## Console, queue, and scheduling integration

The caller that handles an exception reports it once.
A nested command or synchronous queue job that rethrows leaves reporting to its caller.
For example, an HTTP request that dispatches a synchronous job reports its failure with the request route.
If your application catches a failure from `ConsoleCommandRunner.ExecuteAsync` or a synchronous dispatch, report it there.
Queue workers (`JobRunner` and `Worker`) and `Scheduler` automatically report failed jobs, worker errors, and failed scheduled tasks through the registered `IApplicationExceptionHandler` without disrupting settlement or loop execution.
