using Larasharp.Framework.Logging.Contracts;
using System.Globalization;

namespace Larasharp.Framework.Logging.Drivers;

internal sealed class SinglePathLogDriver : ILogDriver
{
    private const string DailyPrefix = "larasharp-";
    private static readonly Lock RegistryGate = new();
    private static readonly Dictionary<string, PathLock> PathLocks = new(StringComparer.Ordinal);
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

    internal static int ActiveLockCount
    {
        get
        {
            lock (RegistryGate)
                return PathLocks.Count;
        }
    }

    public async Task WriteAsync(LogEntry entry, CancellationToken cancellationToken)
    {
        var pathLock = RentLock(path);
        var acquired = false;
        try
        {
            await pathLock.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            acquired = true;
            if (daily)
            {
                await WriteDailyAsync(entry, cancellationToken).ConfigureAwait(false);
                return;
            }
            var parent = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);
            await LogFiles.AppendLineAsync(path, entry.Json, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (acquired)
                pathLock.Gate.Release();
            ReturnLock(path, pathLock);
        }
    }

    private async Task WriteDailyAsync(LogEntry entry, CancellationToken cancellationToken)
    {
        var date = DateOnly.FromDateTime(entry.Timestamp.UtcDateTime);
        Directory.CreateDirectory(path);
        var target = Path.Combine(path, DailyPrefix + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".log");
        await LogFiles.AppendLineAsync(target, entry.Json, cancellationToken).ConfigureAwait(false);
        if (lastCleanup != date)
        {
            LogFiles.CleanDirectory(path, date, retentionDays);
            lastCleanup = date;
        }
    }

    private static PathLock RentLock(string key)
    {
        lock (RegistryGate)
        {
            if (!PathLocks.TryGetValue(key, out var entry))
            {
                entry = new PathLock();
                PathLocks[key] = entry;
            }
            entry.RefCount++;
            return entry;
        }
    }

    private static void ReturnLock(string key, PathLock entry)
    {
        bool dispose;
        lock (RegistryGate)
        {
            entry.RefCount--;
            dispose = entry.RefCount == 0;
            if (dispose)
                PathLocks.Remove(key);
        }
        if (dispose)
            entry.Gate.Dispose();
    }

    private sealed class PathLock
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public int RefCount;
    }
}
