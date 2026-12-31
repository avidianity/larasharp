using Larasharp.Framework.Logging.Contracts;
using System.Globalization;

namespace Larasharp.Framework.Logging.Drivers;

internal sealed class SinglePathLogDriver : ILogDriver
{
    private const string DailyPrefix = "larasharp-";
    private readonly string path;
    private readonly bool daily;
    private readonly int retentionDays;
    private DateOnly? lastCleanup;

    public SinglePathLogDriver(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        path = Path.GetFullPath(filePath);
    }

    public SinglePathLogDriver(string directory, int retentionDays)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(retentionDays);
        path = Path.GetFullPath(directory);
        daily = true;
        this.retentionDays = retentionDays;
    }

    internal static int ActiveLockCount => LogFiles.ActivePathLockCount;

    public Task WriteAsync(LogEntry entry, CancellationToken cancellationToken)
    {
        if (daily)
        {
            var date = DateOnly.FromDateTime(entry.Timestamp.UtcDateTime);
            var target = Path.Combine(path, DailyPrefix + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".log");
            return LogFiles.WithPathLockAsync(target, ct => WriteDailyAsync(target, date, entry, ct), cancellationToken);
        }

        return LogFiles.WithPathLockAsync(path, async ct =>
        {
            var parent = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);
            await LogFiles.AppendLineAsync(path, entry.Json, ct).ConfigureAwait(false);
        }, cancellationToken);
    }

    private async Task WriteDailyAsync(string target, DateOnly date, LogEntry entry, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(path);
        await LogFiles.AppendLineAsync(target, entry.Json, cancellationToken).ConfigureAwait(false);
        if (lastCleanup != date)
        {
            LogFiles.CleanDirectory(path, date, retentionDays);
            lastCleanup = date;
        }
    }
}
