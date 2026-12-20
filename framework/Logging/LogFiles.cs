using Larasharp.Framework.Support;
using System.Globalization;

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
            await File.AppendAllTextAsync(path, line + Environment.NewLine, token).ConfigureAwait(false);
            if (daily && lastCleanup != date)
                Clean(date, retention);
        }
        finally
        {
            writer.Release();
        }
    }

    public Task PailAsync(TextWriter output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(output);
        return singleFile
            ? PailSingleAsync(output, cancellationToken)
            : PailDailyAsync(output, cancellationToken);
    }

    private async Task PailSingleAsync(TextWriter output, CancellationToken cancellationToken)
    {
        var path = SinglePath();
        long offset = 0;
        while (true)
        {
            offset = await DrainAsync(path, offset, output, cancellationToken).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromMilliseconds(250), clock, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task PailDailyAsync(TextWriter output, CancellationToken cancellationToken)
    {
        var date = clock.Today();
        long offset = 0;
        while (true)
        {
            var today = clock.Today();
            while (date < today)
            {
                await DrainAsync(DailyPath(date), offset, output, cancellationToken).ConfigureAwait(false);
                offset = 0;
                date = date.AddDays(1);
            }
            if (today < date)
            {
                offset = 0;
                date = today;
            }
            offset = await DrainAsync(DailyPath(date), offset, output, cancellationToken).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromMilliseconds(250), clock, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<long> DrainAsync(string path, long offset, TextWriter output, CancellationToken token)
    {
        if (!File.Exists(path))
            return 0;
        try
        {
            return await CopyAsync(path, offset, output, token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return 0;
        }
    }

    private static async Task<long> CopyAsync(string path, long offset, TextWriter output, CancellationToken token)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        stream.Position = offset > stream.Length ? 0 : offset;
        using var reader = new StreamReader(stream);
        while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
            await output.WriteLineAsync(line.AsMemory(), token).ConfigureAwait(false);
        return stream.Position;
    }

    private string SinglePath() => Path.Combine(directory, "larasharp.log");

    private string DailyPath(DateOnly date) =>
        Path.Combine(directory, Prefix + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".log");

    private void Clean(DateOnly date, int retention)
    {
        foreach (var path in Directory.EnumerateFiles(directory, Prefix + "????-??-??.log"))
        {
            var suffix = Path.GetFileNameWithoutExtension(path)[Prefix.Length..];
            if (DateOnly.TryParseExact(suffix, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None,
                out var day) && date.DayNumber - day.DayNumber >= retention)
                File.Delete(path);
        }
        lastCleanup = date;
    }
}
