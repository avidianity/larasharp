using Larasharp.Framework.Logging.Contracts;
namespace Larasharp.Framework.Logging.Drivers;

internal sealed class FileLogDriver(LogFiles files, bool daily, int retention) : ILogDriver
{
    public Task WriteAsync(LogEntry entry, CancellationToken cancellationToken) =>
        files.AppendAsync(daily, DateOnly.FromDateTime(entry.Timestamp.UtcDateTime), retention, entry.Json, cancellationToken);
}
