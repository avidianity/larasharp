using System.Reflection;

namespace Larasharp.Framework.Console;

/// <summary>Reads localized command messages.</summary>
public static class CommandMessages
{
    private static readonly Lazy<Dictionary<string, string>> Embedded =
        new(() => LoadEmbedded(typeof(CommandRegistry).Assembly, "Larasharp.Framework.Console.cli.txt"));

    internal static string Get(string key, string baseDirectory) =>
        Get(key, baseDirectory, "cli.txt", Embedded.Value);

    /// <summary>Looks up a message with the package defaults as fallback.</summary>
    public static string Get(string key, string baseDirectory, string fileName, IReadOnlyDictionary<string, string> fallback)
    {
        ArgumentNullException.ThrowIfNull(fallback);
        var prefix = key + " ";
        var path = Path.Combine(baseDirectory, "lang", "en", fileName);
        if (File.Exists(path) && FindDiskMessage(path, prefix) is { } disk)
            return disk;
        if (fallback.TryGetValue(key, out var message))
            return message;
        throw new KeyNotFoundException($"Missing CLI message key '{key}'.");
    }

    internal static Dictionary<string, string> LoadEmbedded(Assembly assembly, string resourceName)
    {
        using var stream = assembly.GetManifestResourceStream(resourceName)!;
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

    private static string? FindDiskMessage(string path, string prefix)
    {
        var match = File.ReadLines(path).FirstOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal));
        return match is null ? null : match[prefix.Length..];
    }
}
