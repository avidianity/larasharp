using System.Globalization;

namespace Shop.App.Support;

/// <summary>Writes what a process did into a file of its own, outside of every database.</summary>
internal static class Journal
{
    private static readonly Lock Gate = new();

    internal static string Cell { get; } = Environment.GetEnvironmentVariable("APP_INSTANCE") ?? "none";

    internal static string Version { get; } = typeof(Journal).Assembly.GetName().Version!.ToString(3);

    internal static void Write(string what, string tenant, string subject)
    {
        if (Environment.GetEnvironmentVariable("JOURNAL_DIR") is not { Length: > 0 } folder)
            return;
        var line = string.Create(
            CultureInfo.InvariantCulture,
            $"{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()} {what} {tenant} {subject} {Cell} {Version} {Environment.ProcessId}\n");
        lock (Gate)
            File.AppendAllText(Path.Combine(folder, string.Create(CultureInfo.InvariantCulture, $"{Cell}-{Environment.ProcessId}.journal")), line);
    }
}
