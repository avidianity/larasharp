namespace Larasharp.Framework.Foundation.Contracts;

/// <summary>Central application exception handler for reporting, mapping, context enrichment, and rendering.</summary>
public interface IApplicationExceptionHandler
{
    /// <summary>Reports an exception through configured callbacks and default logging.</summary>
    Task ReportAsync(Exception exception, CancellationToken cancellationToken = default);

    /// <summary>Reports an exception with additional contextual data.</summary>
    Task ReportAsync(
        Exception exception,
        IReadOnlyDictionary<string, object?>? context,
        CancellationToken cancellationToken = default);

    /// <summary>Determines whether the given exception should be reported.</summary>
    bool ShouldReport(Exception exception);

    /// <summary>Maps an exception to a replacement exception using configured mappers.</summary>
    Exception Map(Exception exception);

    /// <summary>Gathers merged global and exception-specific diagnostic context.</summary>
    IReadOnlyDictionary<string, object?> GetContext(Exception exception);

    /// <summary>Resolves the configured log level for the given exception.</summary>
    LogLevel GetLogLevel(Exception exception);

    /// <summary>Attempts to render an exception for a host context using custom renderers or <see cref="IRenderableException"/>.</summary>
    object? Render(Exception exception, object context);

    /// <summary>Determines whether the exception should be rendered as JSON for the given host context, or <see langword="null"/> to use the host default.</summary>
    bool? ShouldRenderJson(object context, Exception exception);

    /// <summary>Applies any configured response customizers after rendering an exception.</summary>
    object CustomizeResponse(object response, Exception exception, object context);
}
