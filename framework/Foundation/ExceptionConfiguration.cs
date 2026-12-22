namespace Larasharp.Framework.Foundation;

/// <summary>Fluent configuration for application exception reporting, mapping, context, and rendering.</summary>
public sealed class ExceptionConfiguration
{
    private readonly List<ReportableCallback> reportCallbacks = [];
    private readonly HashSet<Type> dontReport = [];
    private readonly HashSet<Type> stopIgnoring = [];
    private readonly List<Func<Exception, ExceptionThrottle?>> throttleSelectors = [];
    private readonly Dictionary<Type, LogLevel> levels = [];
    private readonly List<Func<IReadOnlyDictionary<string, object?>>> contextProviders = [];
    private readonly List<(Type SourceType, Func<Exception, Exception> Mapper)> mappers = [];
    private readonly List<(Type ExceptionType, Func<Exception, object, object?> Renderer)> renderers = [];
    private readonly List<Func<object, Exception, bool>> jsonPredicates = [];
    private readonly List<Func<object, Exception, object, object>> responseCustomizers = [];
    private bool deduplicate;

    internal IReadOnlyList<ReportableCallback> ReportCallbacks => reportCallbacks;

    internal IReadOnlySet<Type> DontReportTypes => dontReport;

    internal IReadOnlySet<Type> StopIgnoringTypes => stopIgnoring;

    internal bool DeduplicateReports => deduplicate;

    internal IReadOnlyList<Func<Exception, ExceptionThrottle?>> ThrottleSelectors => throttleSelectors;

    internal IReadOnlyDictionary<Type, LogLevel> LogLevels => levels;

    internal IReadOnlyList<Func<IReadOnlyDictionary<string, object?>>> ContextProviders => contextProviders;

    internal IReadOnlyList<(Type SourceType, Func<Exception, Exception> Mapper)> Mappers => mappers;

    internal IReadOnlyList<(Type ExceptionType, Func<Exception, object, object?> Renderer)> Renderers => renderers;

    internal IReadOnlyList<Func<object, Exception, bool>> JsonPredicates => jsonPredicates;

    internal IReadOnlyList<Func<object, Exception, object, object>> ResponseCustomizers => responseCustomizers;

    /// <summary>Registers a synchronous report callback for exceptions assignable to <typeparamref name="TException"/>.</summary>
    public ReportableCallback Report<TException>(Action<TException> handler) where TException : Exception
    {
        ArgumentNullException.ThrowIfNull(handler);
        return AddReportCallback<TException>((exception, _) =>
        {
            handler(exception);
            return Task.FromResult(true);
        });
    }

    /// <summary>Registers an asynchronous report callback for exceptions assignable to <typeparamref name="TException"/>.</summary>
    public ReportableCallback Report<TException>(Func<TException, Task> handler) where TException : Exception
    {
        ArgumentNullException.ThrowIfNull(handler);
        return AddReportCallback<TException>(async (exception, _) =>
        {
            await handler(exception).ConfigureAwait(false);
            return true;
        });
    }

    /// <summary>Registers an asynchronous report callback with cancellation support.</summary>
    public ReportableCallback Report<TException>(Func<TException, CancellationToken, Task> handler) where TException : Exception
    {
        ArgumentNullException.ThrowIfNull(handler);
        return AddReportCallback<TException>(async (exception, token) =>
        {
            await handler(exception, token).ConfigureAwait(false);
            return true;
        });
    }

    /// <summary>Registers a synchronous report callback; return <see langword="false"/> to stop further reporting.</summary>
    public ReportableCallback Reportable<TException>(Func<TException, bool> handler) where TException : Exception
    {
        ArgumentNullException.ThrowIfNull(handler);
        return AddReportCallback<TException>((exception, _) => Task.FromResult(handler(exception)));
    }

    /// <summary>Registers an asynchronous report callback; return <see langword="false"/> to stop further reporting.</summary>
    public ReportableCallback Reportable<TException>(Func<TException, CancellationToken, Task<bool>> handler) where TException : Exception
    {
        ArgumentNullException.ThrowIfNull(handler);
        return AddReportCallback(handler);
    }

    /// <summary>Registers a synchronous report callback as an alias for <see cref="Report{TException}(Action{TException})"/>.</summary>
    public ReportableCallback Reportable<TException>(Action<TException> handler) where TException : Exception =>
        Report(handler);

    /// <summary>Excludes <typeparamref name="TException"/> and its subtypes from exception reporting.</summary>
    public ExceptionConfiguration DontReport<TException>() where TException : Exception =>
        DontReport(typeof(TException));

    /// <summary>Excludes <paramref name="exceptionType"/> and its subtypes from exception reporting.</summary>
    public ExceptionConfiguration DontReport(Type exceptionType)
    {
        ValidateExceptionType(exceptionType, nameof(exceptionType));
        stopIgnoring.Remove(exceptionType);
        dontReport.Add(exceptionType);
        return this;
    }

    /// <summary>Excludes <typeparamref name="TException"/> and its subtypes from exception reporting.</summary>
    public ExceptionConfiguration Ignore<TException>() where TException : Exception =>
        DontReport<TException>();

    /// <summary>Re-enables reporting for <typeparamref name="TException"/> even if excluded by configuration or <see cref="DontReportAttribute"/>.</summary>
    public ExceptionConfiguration StopIgnoring<TException>() where TException : Exception =>
        StopIgnoring(typeof(TException));

    /// <summary>Re-enables reporting for <paramref name="exceptionType"/> even if excluded by configuration or <see cref="DontReportAttribute"/>.</summary>
    public ExceptionConfiguration StopIgnoring(Type exceptionType)
    {
        ValidateExceptionType(exceptionType, nameof(exceptionType));
        dontReport.Remove(exceptionType);
        stopIgnoring.Add(exceptionType);
        return this;
    }

    /// <summary>Ensures each exception instance is reported at most once.</summary>
    public ExceptionConfiguration DontReportDuplicates()
    {
        deduplicate = true;
        return this;
    }

    /// <summary>Registers a throttling selector evaluated before reporting an exception.</summary>
    public ExceptionConfiguration Throttle(Func<Exception, ExceptionThrottle?> selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        throttleSelectors.Add(selector);
        return this;
    }

    /// <summary>Assigns a <see cref="LogLevel"/> to exceptions assignable to <typeparamref name="TException"/>.</summary>
    public ExceptionConfiguration Level<TException>(LogLevel level) where TException : Exception =>
        Level(typeof(TException), level);

    /// <summary>Assigns a <see cref="LogLevel"/> to exceptions assignable to <paramref name="exceptionType"/>.</summary>
    public ExceptionConfiguration Level(Type exceptionType, LogLevel level)
    {
        ValidateExceptionType(exceptionType, nameof(exceptionType));
        levels[exceptionType] = level;
        return this;
    }

    /// <summary>Registers a global context provider included whenever exceptions are reported.</summary>
    public ExceptionConfiguration Context(Func<IReadOnlyDictionary<string, object?>> provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        contextProviders.Add(provider);
        return this;
    }

    /// <summary>Maps exceptions assignable to <typeparamref name="TSource"/> into <typeparamref name="TTarget"/> before reporting and rendering.</summary>
    public ExceptionConfiguration Map<TSource, TTarget>(Func<TSource, TTarget> mapper)
        where TSource : Exception
        where TTarget : Exception
    {
        ArgumentNullException.ThrowIfNull(mapper);
        mappers.Add((typeof(TSource), exception => mapper((TSource)exception)));
        return this;
    }

    /// <summary>Registers a custom renderer for exceptions assignable to <typeparamref name="TException"/>.</summary>
    public ExceptionConfiguration Render<TException>(Func<TException, object, object?> renderer) where TException : Exception
    {
        ArgumentNullException.ThrowIfNull(renderer);
        renderers.Add((typeof(TException), (exception, context) => renderer((TException)exception, context)));
        return this;
    }

    /// <summary>Registers a custom renderer as an alias for <see cref="Render{TException}"/>.</summary>
    public ExceptionConfiguration Renderable<TException>(Func<TException, object, object?> renderer) where TException : Exception =>
        Render(renderer);

    /// <summary>Configures a predicate controlling whether responses should be rendered as JSON.</summary>
    public ExceptionConfiguration ShouldRenderJsonWhen(Func<object, Exception, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        jsonPredicates.Add(predicate);
        return this;
    }

    /// <summary>Registers a post-render hook that can inspect or replace rendered error responses.</summary>
    public ExceptionConfiguration RespondUsing(Func<object, Exception, object, object> customizer)
    {
        ArgumentNullException.ThrowIfNull(customizer);
        responseCustomizers.Add(customizer);
        return this;
    }

    private ReportableCallback AddReportCallback<TException>(Func<TException, CancellationToken, Task<bool>> handler)
        where TException : Exception
    {
        var callback = new ReportableCallback(
            typeof(TException),
            (exception, token) => handler((TException)exception, token));
        reportCallbacks.Add(callback);
        return callback;
    }

    private static void ValidateExceptionType(Type exceptionType, string paramName)
    {
        ArgumentNullException.ThrowIfNull(exceptionType, paramName);
        if (!typeof(Exception).IsAssignableFrom(exceptionType))
            throw new ArgumentException($"Type {exceptionType.FullName} must derive from System.Exception.", paramName);
    }
}
