using Larasharp.Framework.Support;
using System.Buffers;
using System.Globalization;
using System.Text;

namespace Larasharp.Framework.Logging;

public sealed class LogFiles(string directory, Clock clock, bool singleFile) : IDisposable
{
    private const string Prefix = "larasharp-";
    internal const int MaxLineBytes = 1024 * 1024;
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly Lock PathLockGate = new();
    private static readonly Dictionary<string, PathLock> PathLocks = new(PathComparer);
    private readonly SemaphoreSlim writer = new(1, 1);
    private DateOnly? lastCleanup;

    public LogFiles(string directory, Clock clock) : this(directory, clock, false) { }

    internal static int ActivePathLockCount
    {
        get
        {
            lock (PathLockGate)
                return PathLocks.Count;
        }
    }

    public void Dispose() => writer.Dispose();

    internal async Task AppendAsync(bool daily, DateOnly date, int retention, string line, CancellationToken token)
    {
        var path = Path.GetFullPath(daily ? DailyPath(date) : SinglePath());
        await WithPathLockAsync(path, async ct =>
        {
            await writer.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                Directory.CreateDirectory(directory);
                await AppendLineAsync(path, line, ct).ConfigureAwait(false);
                if (daily && lastCleanup != date)
                    Clean(date, retention);
            }
            finally
            {
                writer.Release();
            }
        }, token).ConfigureAwait(false);
    }

    public Task PailAsync(TextWriter output, CancellationToken cancellationToken) =>
        PailAsync(output, filter: null, cancellationToken);

    public Task PailAsync(TextWriter output, PailFilter? filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(output);
        return singleFile
            ? PailSingleAsync(output, filter, cancellationToken)
            : PailDailyAsync(output, filter, cancellationToken);
    }

    private async Task PailSingleAsync(TextWriter output, PailFilter? filter, CancellationToken cancellationToken)
    {
        var path = SinglePath();
        long offset = 0;
        while (true)
        {
            offset = await DrainAsync(path, offset, output, filter, cancellationToken).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromMilliseconds(250), clock, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task PailDailyAsync(TextWriter output, PailFilter? filter, CancellationToken cancellationToken)
    {
        var date = clock.Today();
        long offset = 0;
        while (true)
        {
            var today = clock.Today();
            while (date < today)
            {
                await DrainAsync(DailyPath(date), offset, output, filter, cancellationToken).ConfigureAwait(false);
                offset = 0;
                date = date.AddDays(1);
            }
            if (today < date)
            {
                offset = 0;
                date = today;
            }
            offset = await DrainAsync(DailyPath(date), offset, output, filter, cancellationToken).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromMilliseconds(250), clock, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<long> DrainAsync(string path, long offset, TextWriter output, PailFilter? filter, CancellationToken token)
    {
        if (!File.Exists(path))
            return 0;
        try
        {
            return await CopyAsync(path, offset, output, filter, token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return 0;
        }
    }

    private static async Task<long> CopyAsync(string path, long offset, TextWriter output, PailFilter? filter, CancellationToken token)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var position = offset > stream.Length ? 0 : offset;
        stream.Position = position;
        var chunk = new byte[4096];
        var pending = new ArrayBufferWriter<byte>();
        var skipped = 0L;
        int read;
        while ((read = await stream.ReadAsync(chunk, token).ConfigureAwait(false)) > 0)
        {
            var start = 0;
            for (var i = 0; i < read; i++)
            {
                if (chunk[i] != (byte)'\n')
                    continue;
                AppendBounded(pending, chunk.AsSpan(start, i - start), ref skipped);
                position += pending.WrittenCount + skipped + 1;
                var line = DecodeLine(pending.WrittenSpan);
                pending.ResetWrittenCount();
                skipped = 0;
                if (filter is null || filter.Matches(line))
                    await output.WriteLineAsync(line.AsMemory(), token).ConfigureAwait(false);
                start = i + 1;
            }
            if (start < read)
                AppendBounded(pending, chunk.AsSpan(start, read - start), ref skipped);
        }
        return position;
    }

    private static void AppendBounded(ArrayBufferWriter<byte> pending, ReadOnlySpan<byte> segment, ref long skipped)
    {
        var remaining = MaxLineBytes - pending.WrittenCount;
        if (remaining > 0)
        {
            var take = Math.Min(remaining, segment.Length);
            pending.Write(segment[..take]);
            skipped += segment.Length - take;
        }
        else
        {
            skipped += segment.Length;
        }
    }

    private static string DecodeLine(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > 0 && bytes[^1] == (byte)'\r')
            bytes = bytes[..^1];
        return Encoding.UTF8.GetString(bytes);
    }

    private string SinglePath() => Path.Combine(directory, "larasharp.log");

    private string DailyPath(DateOnly date) =>
        Path.Combine(directory, Prefix + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".log");

    private void Clean(DateOnly date, int retention)
    {
        CleanDirectory(directory, date, retention);
        lastCleanup = date;
    }

    internal static async Task AppendLineAsync(string path, string line, CancellationToken token)
    {
        var bytes = Encoding.UTF8.GetBytes(line + Environment.NewLine);
        using var stream = new FileStream(
            path,
            FileMode.Append,
            FileAccess.Write,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 0,
            useAsync: true);
        await stream.WriteAsync(bytes, token).ConfigureAwait(false);
    }

    internal static async Task WithPathLockAsync(string path, Func<CancellationToken, Task> action, CancellationToken token)
    {
        var key = Path.GetFullPath(path);
        var pathLock = RentLock(key);
        var acquired = false;
        try
        {
            await pathLock.Gate.WaitAsync(token).ConfigureAwait(false);
            acquired = true;
            await action(token).ConfigureAwait(false);
        }
        finally
        {
            if (acquired)
                pathLock.Gate.Release();
            ReturnLock(key, pathLock);
        }
    }

    internal static void CleanDirectory(string directory, DateOnly date, int retention)
    {
        foreach (var path in Directory.EnumerateFiles(directory, Prefix + "????-??-??.log"))
        {
            var suffix = Path.GetFileNameWithoutExtension(path)[Prefix.Length..];
            if (DateOnly.TryParseExact(suffix, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None,
                out var day) && date.DayNumber - day.DayNumber >= retention)
            {
                try
                {
                    File.Delete(path);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // Another reader or process may hold an old log file open or remove it concurrently.
                }
            }
        }
    }

    private static PathLock RentLock(string key)
    {
        lock (PathLockGate)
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
        lock (PathLockGate)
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
