namespace Larasharp.Framework.Foundation.Contracts;

/// <summary>Receives unhandled exceptions after filtering, throttling, and custom callbacks when default logging runs.</summary>
public interface IExceptionReportSink
{
    /// <summary>Records an exception at the resolved log level with merged diagnostic context.</summary>
    Task ReportAsync(
        Exception exception,
        LogLevel level,
        IReadOnlyDictionary<string, object?> context,
        CancellationToken cancellationToken = default);
}
