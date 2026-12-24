using System.Collections.Concurrent;
using System.Reflection;

namespace Larasharp.Framework.Database;

/// <summary>Caches named SQL files from disk overrides and embedded assembly resources.</summary>
public static class SqlFileCatalog
{
    private static readonly ConcurrentDictionary<(Assembly Assembly, string Resource), string> Embedded = new();
    private static readonly ConcurrentDictionary<string, CachedFile> Disk = new(StringComparer.Ordinal);

    public static string Read(string queriesDirectory, string driver, string name, Assembly? fallbackAssembly = null, string? resourcePrefix = null)
    {
        ValidateSegment(driver, "Expected a database driver name.", nameof(driver));
        ValidateSegment(name, "Expected a query name.", nameof(name));
        var file = Path.Combine(queriesDirectory, driver, name + ".sql");
        if (File.Exists(file))
            return ReadDisk(file);
        var assembly = fallbackAssembly ?? typeof(SqlFileCatalog).Assembly;
        var prefix = resourcePrefix ?? "Larasharp.Framework.Database.Queries.";
        var resource = $"{prefix}{driver}.{name}.sql";
        return ReadEmbedded(assembly, resource, name, file);
    }

    internal static void ValidateSegment(string value, string message, string paramName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, paramName);
        if (Path.GetFileName(value) != value || value is "." or ".."
            || value.Contains('/', StringComparison.Ordinal) || value.Contains('\\', StringComparison.Ordinal))
        {
            throw new ArgumentException(message, paramName);
        }
    }

    private static string ReadDisk(string file)
    {
        var info = new FileInfo(file);
        var ticks = info.LastWriteTimeUtc.Ticks;
        var length = info.Length;
        if (Disk.TryGetValue(file, out var cached) && cached.Ticks == ticks && cached.Length == length)
            return cached.Content;
        var content = File.ReadAllText(file);
        Disk[file] = new(ticks, length, content);
        return content;
    }

    internal static string ReadEmbedded(Assembly assembly, string resource, string name, string? file = null)
    {
        if (Embedded.TryGetValue((assembly, resource), out var cached))
            return cached;
        using var stream = assembly.GetManifestResourceStream(resource)
            ?? throw (file is null
                ? new InvalidOperationException($"Missing embedded resource {resource}.")
                : new FileNotFoundException($"SQL query '{name}' was not found.", file));
        using var reader = new StreamReader(stream);
        var content = reader.ReadToEnd();
        return Embedded.GetOrAdd((assembly, resource), content);
    }

    private readonly record struct CachedFile(long Ticks, long Length, string Content);
}
