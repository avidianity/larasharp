using Larasharp.Framework.Logging.Contracts;
using Larasharp.Framework.Configuration;

namespace Larasharp.Framework.Logging.Drivers;

public sealed class OpenTelemetryLogDriver(ILogger logger) : ILogDriver
{
    private readonly ILogger logger = logger ?? throw new ArgumentNullException(nameof(logger));

    public Task WriteAsync(LogEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        cancellationToken.ThrowIfCancellationRequested();
        var level = entry.Level switch
        {
            <= Severity.Critical => LogLevel.Critical,
            Severity.Error => LogLevel.Error,
            Severity.Warning => LogLevel.Warning,
            Severity.Debug => LogLevel.Debug,
            _ => LogLevel.Information,
        };
        logger.Log(level, new EventId((int)entry.Level), entry.Json, null, static (state, _) => state);
        return Task.CompletedTask;
    }
}
