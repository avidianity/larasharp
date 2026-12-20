using Larasharp.Framework.Support;
using System.Globalization;

namespace Larasharp.Framework.Logging;

public sealed class LogFiles(string directory, Clock clock) : IDisposable
{
    private const string Prefix = "larasharp-";
    private readonly SemaphoreSlim writer = new(1, 1);
    private DateOnly? lastCleanup;

    public void Dispose() => writer.Dispose();

    internal async Task AppendAsync(bool daily, DateOnly date, int retention, string line, CancellationToken token)
    {
        await writer.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(directory);
            var path = daily ? DailyPath(date) : Path.Combine(directory, "larasharp.log");
            await File.AppendAllTextAsync(path, line + Environment.NewLine, token).ConfigureAwait(false);
            if (daily && lastCleanup != date)
                Clean(date, retention);
        }
        finally
        {
            writer.Release();
        }
    }

    public async Task PailAsync(TextWriter output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(output);
        var date = clock.Today();
        long offset = 0;
        while (true)
        {
            var today = clock.Today();
            if (today != date)
            {
                await DrainAsync(DailyPath(date), offset, output, cancellationToken).ConfigureAwait(false);
                offset = 0;
                date = today;
            }
            offset = await DrainAsync(DailyPath(date), offset, output, cancellationToken).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromMilliseconds(250), clock, cancellationToken).ConfigureAwait(false);
        }
    }

    private static Task<long> DrainAsync(string path, long offset, TextWriter output, CancellationToken token) =>
        File.Exists(path) ? CopyAsync(path, offset, output, token) : Task.FromResult(offset);

    private static async Task<long> CopyAsync(string path, long offset, TextWriter output, CancellationToken token)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        stream.Position = offset > stream.Length ? 0 : offset;
        using var reader = new StreamReader(stream);
        while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
            await output.WriteLineAsync(line.AsMemory(), token).ConfigureAwait(false);
        return stream.Position;
    }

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
