using Larasharp.Framework.Logging.Contracts;
using System.Collections.Concurrent;
using System.Globalization;

namespace Larasharp.Framework.Logging.Drivers;

internal sealed class SinglePathLogDriver : ILogDriver
{
    private const string DailyPrefix = "larasharp-";
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> PathLocks = new(StringComparer.Ordinal);
    private readonly string path;
    private readonly bool daily;
    private readonly int retentionDays;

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

    public async Task WriteAsync(LogEntry entry, CancellationToken cancellationToken)
    {
        var gate = PathLocks.GetOrAdd(path, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (daily)
            {
                var date = DateOnly.FromDateTime(entry.Timestamp.UtcDateTime);
                Directory.CreateDirectory(path);
                var target = Path.Combine(path, DailyPrefix + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".log");
                await File.AppendAllTextAsync(target, entry.Json + Environment.NewLine, cancellationToken).ConfigureAwait(false);
                LogFiles.CleanDirectory(path, date, retentionDays);
                return;
            }

            var parent = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);
            await File.AppendAllTextAsync(path, entry.Json + Environment.NewLine, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }
}
