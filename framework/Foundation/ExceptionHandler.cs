using Larasharp.Framework.Foundation.Isolation;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Larasharp.Framework.Foundation;

/// <summary>Default implementation of <see cref="IApplicationExceptionHandler"/>.</summary>
public sealed partial class ExceptionHandler : IApplicationExceptionHandler
{
    private readonly AsyncLocal<bool> reporting = new();
    private static readonly object ReportedMarker = new();

    private readonly ReportableCallback[] reportCallbacks;
    private readonly HashSet<Type> dontReport;
    private readonly HashSet<Type> stopIgnoring;
    private readonly bool deduplicate;
    private readonly Func<Exception, ExceptionThrottle?>[] throttleSelectors;
    private readonly Dictionary<Type, LogLevel> levels;
    private readonly Func<IReadOnlyDictionary<string, object?>>[] contextProviders;
    private readonly (Type SourceType, Func<Exception, Exception> Mapper)[] mappers;
    private readonly (Type ExceptionType, Func<Exception, object, object?> Renderer)[] renderers;
    private readonly Func<object, Exception, bool>[] jsonPredicates;
    private readonly Func<object, Exception, object, object>[] responseCustomizers;
    private readonly ILogger<ExceptionHandler> logger;
    private readonly IExceptionReportSink[] sinks;
    private readonly ExceptionThrottleTracker throttleTracker;
    private readonly ConditionalWeakTable<Exception, object> reported = new();

    /// <summary>Initializes a new instance of the <see cref="ExceptionHandler"/> class.</summary>
    public ExceptionHandler(
        ExceptionConfiguration configuration,
        TimeProvider? time = null,
        ILogger<ExceptionHandler>? logger = null,
        IEnumerable<IExceptionReportSink>? sinks = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        reportCallbacks = [.. configuration.ReportCallbacks];
        dontReport = [.. configuration.DontReportTypes];
        stopIgnoring = [.. configuration.StopIgnoringTypes];
        deduplicate = configuration.DeduplicateReports;
        throttleSelectors = [.. configuration.ThrottleSelectors];
        levels = new Dictionary<Type, LogLevel>(configuration.LogLevels);
        contextProviders = [.. configuration.ContextProviders];
        mappers = [.. configuration.Mappers];
        renderers = [.. configuration.Renderers];
        jsonPredicates = [.. configuration.JsonPredicates];
        responseCustomizers = [.. configuration.ResponseCustomizers];
        this.logger = logger ?? NullLogger<ExceptionHandler>.Instance;
        this.sinks = sinks is null ? [] : [.. sinks];
        throttleTracker = new ExceptionThrottleTracker(time ?? TimeProvider.System);
    }

    /// <inheritdoc />
    public Task ReportAsync(Exception exception, CancellationToken cancellationToken = default) =>
        ReportAsync(exception, context: null, cancellationToken);

    /// <inheritdoc />
    public async Task ReportAsync(
        Exception exception,
        IReadOnlyDictionary<string, object?>? context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (reporting.Value)
            return;
        reporting.Value = true;
        try
        {
            await ReportCoreAsync(exception, context, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            reporting.Value = false;
        }
    }

    private async Task ReportCoreAsync(Exception exception, IReadOnlyDictionary<string, object?>? context, CancellationToken cancellationToken)
    {
        var mapped = Map(exception);
        if (IsIgnored(mapped))
            return;

        if (!ReferenceEquals(exception, mapped))
            IsolationFlow.CopyScope(exception, mapped);
        if (deduplicate && !TryMarkReported(exception, mapped))
            return;

        if (!ShouldPassThrottle(mapped))
            return;

        if (mapped is IReportableException reportable && await InvokeReportableAsync(reportable, cancellationToken).ConfigureAwait(false))
            return;

        if (await InvokeCallbacksAsync(mapped, cancellationToken).ConfigureAwait(false))
            return;

        var mergedContext = BuildContext(exception, mapped, context);
        var level = GetLogLevel(mapped);
        await DispatchDefaultReportAsync(mapped, level, mergedContext, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public bool ShouldReport(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var mapped = Map(exception);
        return !IsIgnored(mapped)
            && (!deduplicate || (!reported.TryGetValue(exception, out _) && !reported.TryGetValue(mapped, out _)));
    }

    /// <inheritdoc />
    public Exception Map(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        foreach (var (sourceType, mapper) in mappers)
        {
            if (sourceType.IsInstanceOfType(exception))
                return mapper(exception) ?? exception;
        }

        return exception;
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, object?> GetContext(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var mapped = Map(exception);
        return BuildContext(exception, mapped, extra: null);
    }

    /// <inheritdoc />
    public LogLevel GetLogLevel(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var mapped = Map(exception);
        for (var current = mapped.GetType(); current is not null; current = current.BaseType)
        {
            if (levels.TryGetValue(current, out var configured))
                return configured;
        }

        return LogLevel.Error;
    }

    /// <inheritdoc />
    public object? Render(Exception exception, object context)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(context);
        var mapped = Map(exception);
        foreach (var (exceptionType, renderer) in renderers)
        {
            if (exceptionType.IsInstanceOfType(mapped) && renderer(mapped, context) is { } rendered)
                return rendered;
        }

        return mapped is IRenderableException renderable ? renderable.Render(context) : null;
    }

    /// <inheritdoc />
    public bool? ShouldRenderJson(object context, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(exception);
        if (jsonPredicates.Length == 0)
            return null;

        var mapped = Map(exception);
        var result = false;
        foreach (var predicate in jsonPredicates)
        {
            if (predicate(context, mapped))
                result = true;
        }

        return result;
    }

    /// <inheritdoc />
    public object CustomizeResponse(object response, Exception exception, object context)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(context);
        var mapped = Map(exception);
        var current = response;
        foreach (var customizer in responseCustomizers)
            current = customizer(current, mapped, context) ?? current;

        return current;
    }

    private bool IsIgnored(Exception exception)
    {
        for (var current = exception.GetType(); current is not null; current = current.BaseType)
        {
            if (stopIgnoring.Contains(current))
                return false;
            if (dontReport.Contains(current) || current.IsDefined(typeof(DontReportAttribute), inherit: false))
                return true;
        }

        return false;
    }

    private bool TryMarkReported(Exception original, Exception mapped)
    {
        if (!reported.TryAdd(original, ReportedMarker))
            return false;

        if (!ReferenceEquals(original, mapped))
            _ = reported.TryAdd(mapped, ReportedMarker);

        return true;
    }

    private bool ShouldPassThrottle(Exception exception)
    {
        foreach (var selector in throttleSelectors)
        {
            if (selector(exception) is { } policy && !throttleTracker.ShouldAllow(exception, policy))
                return false;
        }

        return true;
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Exception reporting must never crash callers when a custom reportable fails.")]
    private async Task<bool> InvokeReportableAsync(IReportableException reportable, CancellationToken cancellationToken)
    {
        try
        {
            return await reportable.ReportAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            LogCallbackFailure(logger, failure);
            return false;
        }
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Exception reporting must never crash callers when a custom callback fails.")]
    private async Task<bool> InvokeCallbacksAsync(Exception exception, CancellationToken cancellationToken)
    {
        foreach (var callback in reportCallbacks)
        {
            if (!callback.Matches(exception))
                continue;

            try
            {
                if (await callback.InvokeAsync(exception, cancellationToken).ConfigureAwait(false))
                    return true;
            }
            catch (Exception failure) when (failure is not OutOfMemoryException)
            {
                LogCallbackFailure(logger, failure);
            }
        }

        return false;
    }

    private Dictionary<string, object?> BuildContext(
        Exception original,
        Exception mapped,
        IReadOnlyDictionary<string, object?>? extra)
    {
        var merged = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var provider in contextProviders)
            MergeContext(merged, InvokeContextProvider(provider));

        if (original is IHasExceptionContext originalContext)
            MergeContext(merged, InvokeExceptionContext(originalContext));

        if (!ReferenceEquals(original, mapped) && mapped is IHasExceptionContext mappedContext)
            MergeContext(merged, InvokeExceptionContext(mappedContext));

        MergeContext(merged, extra);
        return merged;
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A faulty global context provider must not prevent exception reporting.")]
    private IReadOnlyDictionary<string, object?>? InvokeContextProvider(Func<IReadOnlyDictionary<string, object?>> provider)
    {
        try
        {
            return provider();
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            LogCallbackFailure(logger, failure);
            return null;
        }
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A faulty exception context implementation must not prevent exception reporting.")]
    private IReadOnlyDictionary<string, object?>? InvokeExceptionContext(IHasExceptionContext source)
    {
        try
        {
            return source.Context();
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            LogCallbackFailure(logger, failure);
            return null;
        }
    }

    private static void MergeContext(Dictionary<string, object?> target, IReadOnlyDictionary<string, object?>? source)
    {
        if (source is null)
            return;

        foreach (var (key, value) in source)
            target[key] = value;
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A faulty report sink must not crash the caller.")]
    private async Task DispatchDefaultReportAsync(
        Exception exception,
        LogLevel level,
        IReadOnlyDictionary<string, object?> context,
        CancellationToken cancellationToken)
    {
        if (sinks.Length == 0)
        {
            WriteDefaultLog(exception, level, context);
            return;
        }

        foreach (var sink in sinks)
        {
            try
            {
                await sink.ReportAsync(exception, level, context, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception failure) when (failure is not OutOfMemoryException)
            {
                LogCallbackFailure(logger, failure);
            }
        }
    }

    private void WriteDefaultLog(Exception exception, LogLevel level, IReadOnlyDictionary<string, object?> context)
    {
        if (!logger.IsEnabled(level))
            return;

        using var scope = context.Count > 0 ? logger.BeginScope(context) : null;
        var exceptionType = exception.GetType().FullName ?? exception.GetType().Name;
        LogUnhandledException(logger, level, exception, exceptionType, exception.Message);
    }

    [LoggerMessage(Message = "{ExceptionType}: {Message}")]
    private static partial void LogUnhandledException(ILogger logger, LogLevel level, Exception exception, string exceptionType, string message);

    [LoggerMessage(Level = LogLevel.Error, Message = "Exception handler callback failed.")]
    private static partial void LogCallbackFailure(ILogger logger, Exception exception);
}
