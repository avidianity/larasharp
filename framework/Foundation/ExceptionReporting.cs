using Larasharp.Framework.Foundation.Contracts;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Foundation;

/// <summary>Reports application errors without stopping a long-running service if reporting fails.</summary>
public static partial class ExceptionReporting
{
    /// <summary>Uses the supplied handler or resolves one from the current scope.</summary>
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Exception reporting failures must not terminate the worker or scheduler loop.")]
    public static async Task ReportSafelyAsync(
        IServiceProvider? services,
        IApplicationExceptionHandler? explicitHandler,
        ILogger logger,
        string source,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var handler = explicitHandler ?? services?.GetService(typeof(IApplicationExceptionHandler)) as IApplicationExceptionHandler;
        if (handler is null)
            return;
        try
        {
            // A failed reservation can race shutdown. Give the report its own bounded lifetime.
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(2));
            await handler.ReportAsync(exception, limit.Token).WaitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (Exception secondary) when (secondary is not OutOfMemoryException)
        {
            ReportingFailed(logger, source, secondary);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Exception reporting failed in {Source}")]
    private static partial void ReportingFailed(ILogger logger, string source, Exception exception);
}
