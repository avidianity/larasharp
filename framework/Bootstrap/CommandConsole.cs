using Larasharp.Framework.Foundation;
using Larasharp.Framework.Queue;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;

namespace Larasharp.Framework.Bootstrap;

/// <summary>Leaves new console events visible. Only known duplicate exception diagnostics are omitted.</summary>
[ProviderAlias("Console")]
internal sealed class CommandConsole(IOptionsMonitor<ConsoleLoggerOptions> options, IEnumerable<ConsoleFormatter> formatters)
    : ILoggerProvider, ISupportExternalScope
{
    private readonly ConsoleLoggerProvider console = new(options, formatters);

    internal static void Register(IServiceCollection services)
    {
        var entry = services.FirstOrDefault(item => item.ServiceType == typeof(ILoggerProvider)
            && item.ImplementationType == typeof(ConsoleLoggerProvider));
        if (entry is null)
            return;
        services.Remove(entry);
        services.AddSingleton<ILoggerProvider, CommandConsole>();
    }

    public void Dispose() => console.Dispose();

    public void SetScopeProvider(IExternalScopeProvider scopeProvider) => console.SetScopeProvider(scopeProvider);

    public ILogger CreateLogger(string categoryName) => new Filter(categoryName, console.CreateLogger(categoryName));

    private sealed class Filter(string category, ILogger inner) : ILogger
    {
        public bool IsEnabled(LogLevel logLevel) => inner.IsEnabled(logLevel);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => inner.BeginScope(state);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (exception is not null && Duplicates.Contains((category, eventId.Name)))
                return;
            if (exception is not null && Replacements.TryGetValue((category, eventId.Name), out var safe))
            {
                inner.Log(logLevel, eventId, safe, null, static (message, _) => message);
                return;
            }
            inner.Log(logLevel, eventId, state, exception, formatter);
        }
    }

    private const string Host = "Microsoft.Extensions.Hosting.Internal.Host";
    private const string Checks = "Microsoft.Extensions.Diagnostics.HealthChecks.DefaultHealthCheckService";
    private const string ReportingFailed = "Exception reporting failed.";

    /// <summary>Failures of the reporting itself: they stay visible without the text of the exception.</summary>
    private static readonly Dictionary<(string Category, string? Event), string> Replacements = new()
    {
        [(typeof(QueueManager).FullName!, "ReportingFailed")] = ReportingFailed,
        [(typeof(ExceptionHandler).FullName!, "ReportingFailed")] = ReportingFailed,
        [("Larasharp.Framework.Http.Bootstrap.LiveHealthCheck", "ReportingFailed")] = ReportingFailed,
        [(typeof(ExceptionHandler).FullName!, "LogCallbackFailure")] = "Exception handler callback failed.",
    };

    private static readonly HashSet<(string Category, string? Event)> Duplicates =
    [
        (typeof(QueueManager).FullName!, "Released"),
        (typeof(QueueManager).FullName!, "Failed"),
        (typeof(QueueManager).FullName!, "WorkerError"),
        (typeof(QueueManager).FullName!, "ScheduleFailed"),
        (typeof(QueueManager).FullName!, "SchedulePruneFailed"),
        (Host, "BackgroundServiceFaulted"),
        (Host, "BackgroundServiceStoppingHost"),
        (Host, "HostedServiceStartupFaulted"),
        (Host, "StoppedWithException"),
        (Checks, "HealthCheckEnd"),
        (Checks, "HealthCheckError"),
    ];
}
