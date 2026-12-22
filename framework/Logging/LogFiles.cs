using Larasharp.Framework.Support;
using System.Buffers;
using System.Globalization;
using System.Text;

namespace Larasharp.Framework.Logging;

public sealed class LogFiles(string directory, Clock clock, bool singleFile) : IDisposable
{
    private const string Prefix = "larasharp-";
    private readonly SemaphoreSlim writer = new(1, 1);
    private DateOnly? lastCleanup;

    public LogFiles(string directory, Clock clock) : this(directory, clock, false) { }

    public void Dispose() => writer.Dispose();

    internal async Task AppendAsync(bool daily, DateOnly date, int retention, string line, CancellationToken token)
    {
        await writer.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(directory);
            var path = daily ? DailyPath(date) : SinglePath();
            await AppendLineAsync(path, line, token).ConfigureAwait(false);
            if (daily && lastCleanup != date)
                Clean(date, retention);
        }
        finally
        {
            writer.Release();
        }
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
        int read;
        while ((read = await stream.ReadAsync(chunk, token).ConfigureAwait(false)) > 0)
        {
            var start = 0;
            for (var i = 0; i < read; i++)
            {
                if (chunk[i] != (byte)'\n')
                    continue;
                pending.Write(chunk.AsSpan(start, i - start));
                position += pending.WrittenCount + 1;
                var line = DecodeLine(pending.WrittenSpan);
                pending.ResetWrittenCount();
                if (filter is null || filter.Matches(line))
                    await output.WriteLineAsync(line.AsMemory(), token).ConfigureAwait(false);
                start = i + 1;
            }
            if (start < read)
                pending.Write(chunk.AsSpan(start, read - start));
        }
        return position;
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
            bufferSize: 4096,
            useAsync: true);
        await stream.WriteAsync(bytes, token).ConfigureAwait(false);
    }

    internal static void CleanDirectory(string directory, DateOnly date, int retention)
    {
        foreach (var path in Directory.EnumerateFiles(directory, Prefix + "????-??-??.log"))
        {
            var suffix = Path.GetFileNameWithoutExtension(path)[Prefix.Length..];
            if (DateOnly.TryParseExact(suffix, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None,
                out var day) && date.DayNumber - day.DayNumber >= retention)
                File.Delete(path);
        }
    }
}
