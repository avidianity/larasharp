using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Http.Exceptions;

internal sealed partial class HttpErrorReportSink(
    ErrorReporter reporter,
    ILogger<ExceptionHandler> logger) : IExceptionReportSink
{
    private static readonly AsyncLocal<ActiveReport?> Current = new();

    public static IDisposable BeginScope(HttpContext context, HttpException error)
    {
        var previous = Current.Value;
        Current.Value = new ActiveReport(context, error);
        return new ReportScope(previous);
    }

    public Task ReportAsync(
        Exception exception,
        LogLevel level,
        IReadOnlyDictionary<string, object?> context,
        CancellationToken cancellationToken = default)
    {
        if (Current.Value is { } active)
        {
            reporter.Report(active.Context, active.Error, level, context, countStatus: false, exception);
            return Task.CompletedTask;
        }

        if (!logger.IsEnabled(level))
            return Task.CompletedTask;

        using var scope = context.Count > 0 ? logger.BeginScope(context) : null;
        var exceptionType = exception.GetType().FullName ?? exception.GetType().Name;
        LogUnhandledException(logger, level, exception, exceptionType, exception.Message);
        return Task.CompletedTask;
    }

    [LoggerMessage(Message = "{ExceptionType}: {Message}")]
    private static partial void LogUnhandledException(ILogger logger, LogLevel level, Exception exception, string exceptionType, string message);

    private sealed record ActiveReport(HttpContext Context, HttpException Error);

    private sealed class ReportScope(ActiveReport? previous) : IDisposable
    {
        public void Dispose() => Current.Value = previous;
    }
}
