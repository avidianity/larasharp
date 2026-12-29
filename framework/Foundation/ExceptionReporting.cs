using Larasharp.Framework.Foundation.Contracts;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Foundation;

/// <summary>Reports application errors without stopping a long-running service if reporting fails.</summary>
public static partial class ExceptionReporting
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    /// <summary>The default log sink needs a moment after its deadline to say that a report was not delivered.</summary>
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(1);

    /// <summary>Returns the first explanation of an installed package that is safe to show, or null if no package knows the error.</summary>
    public static string? Describe(IServiceProvider? services, Exception exception) =>
        services?.GetService<IEnumerable<IFailureDescriber>>()?.Select(describer => describer.Describe(exception)).FirstOrDefault(static reason => reason is not null);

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
            limit.CancelAfter(Limit);
            var report = handler.ReportAsync(exception, limit.Token);
            // A callback of the application can ignore the token, so the wait ends without it.
            _ = report.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            await report.WaitAsync(Limit + Grace, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception secondary) when (secondary is not OutOfMemoryException)
        {
            ReportingFailed(logger, source, secondary);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Exception reporting failed in {Source}")]
    private static partial void ReportingFailed(ILogger logger, string source, Exception exception);
}
