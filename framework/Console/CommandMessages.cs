namespace Larasharp.Framework.Console;

internal static class CommandMessages
{
    private static readonly Lazy<Dictionary<string, string>> Embedded = new(LoadEmbedded);

    internal static string Get(string key, string baseDirectory)
    {
        var prefix = key + " ";
        var path = Path.Combine(baseDirectory, "lang", "en", "cli.txt");
        if (File.Exists(path) && FindDiskMessage(path, prefix) is { } disk)
            return disk;
        if (Embedded.Value.TryGetValue(key, out var message))
            return message;
        throw new KeyNotFoundException($"Missing CLI message key '{key}'.");
    }

    private static string? FindDiskMessage(string path, string prefix)
    {
        var match = File.ReadLines(path).FirstOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal));
        return match is null ? null : match[prefix.Length..];
    }

    private static Dictionary<string, string> LoadEmbedded()
    {
        using var stream = typeof(CommandRegistry).Assembly.GetManifestResourceStream("Larasharp.Framework.Console.cli.txt")!;
        using var reader = new StreamReader(stream);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            var split = line.IndexOf(' ', StringComparison.Ordinal);
            if (split > 0)
                map[line[..split]] = line[(split + 1)..];
        }
        return map;
    }
}
