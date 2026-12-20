using System.Collections.Concurrent;
using System.Reflection;

namespace Larasharp.Framework.Database;

/// <summary>Caches named SQL files from disk overrides and embedded assembly resources.</summary>
public static class SqlFileCatalog
{
    private static readonly ConcurrentDictionary<(Assembly Assembly, string Resource), string> Embedded = new();
    private static readonly ConcurrentDictionary<string, CachedFile> Disk = new(StringComparer.Ordinal);

    public static string Read(string queriesDirectory, string name, Assembly? fallbackAssembly = null, string? resourcePrefix = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (Path.GetFileName(name) != name)
            throw new ArgumentException("Expected a query name.", nameof(name));
        var file = Path.Combine(queriesDirectory, name + ".sql");
        if (File.Exists(file))
            return ReadDisk(file);
        var assembly = fallbackAssembly ?? typeof(SqlFileCatalog).Assembly;
        var prefix = resourcePrefix ?? "Larasharp.Framework.Database.Queries.";
        var resource = $"{prefix}{name}.sql";
        return ReadEmbedded(assembly, resource, name, file);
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

    private static string ReadEmbedded(Assembly assembly, string resource, string name, string file)
    {
        if (Embedded.TryGetValue((assembly, resource), out var cached))
            return cached;
        using var stream = assembly.GetManifestResourceStream(resource)
            ?? throw new FileNotFoundException($"SQL query '{name}' was not found.", file);
        using var reader = new StreamReader(stream);
        var content = reader.ReadToEnd();
        return Embedded.GetOrAdd((assembly, resource), content);
    }

    private readonly record struct CachedFile(long Ticks, long Length, string Content);
}
