using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Http.Exceptions;

internal sealed partial class HttpErrorReportSink(
    ErrorReporter reporter,
    ILogger<ExceptionHandler> logger,
    [FromKeyedServices(typeof(IExceptionReportSink))] IExceptionReportSink? channel = null) : IExceptionReportSink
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
            if (channel is null)
                reporter.Report(active.Context, active.Error, level, context, countStatus: false, exception);
            else if (reporter.ReportRoute(active.Context, active.Error, exception) is { } route)
            {
                var fields = new Dictionary<string, object?>(context, StringComparer.Ordinal)
                {
                    ["route"] = route,
                    ["status"] = active.Error.Status.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["code"] = active.Error.Code,
                    ["requestId"] = active.Context.TraceIdentifier,
                };
                return channel.ReportAsync(exception, level, fields, cancellationToken);
            }
            return Task.CompletedTask;
        }

        if (channel is not null)
            return channel.ReportAsync(exception, level, context, cancellationToken);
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
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
                Current.Value = previous;
        }
    }
}
