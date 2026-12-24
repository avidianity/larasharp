using Larasharp.Framework.Configuration;
using System.Collections.Concurrent;
using System.Reflection;

namespace Larasharp.Framework.Database;

/// <summary>Caches named SQL files from disk overrides and embedded assembly resources.</summary>
public static class SqlFileCatalog
{
    private static readonly ConcurrentDictionary<(Assembly Assembly, string Resource), string> Embedded = new();
    private static readonly ConcurrentDictionary<string, CachedFile> Disk = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, byte> CleanRoots = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, byte> CleanDriverDirs = new(StringComparer.Ordinal);

    public static string Read(string queriesDirectory, string driver, string name, Assembly? fallbackAssembly = null, string? resourcePrefix = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(driver);
        var normalizedDriver = NormalizeDriver(driver, nameof(driver));
        ValidateSegment(name, "Expected a query name.", nameof(name));
        EnsureNoRootQueries(queriesDirectory, normalizedDriver);
        var driverDir = Path.Combine(queriesDirectory, normalizedDriver);
        EnsureLowercaseSqlExtensions(driverDir);
        var file = Path.Combine(driverDir, name + ".sql");
        if (File.Exists(file))
            return ReadDisk(file);
        var assembly = fallbackAssembly ?? typeof(SqlFileCatalog).Assembly;
        var prefix = resourcePrefix ?? "Larasharp.Framework.Database.Queries.";
        var resource = $"{prefix}{normalizedDriver}.{name}.sql";
        return ReadEmbedded(assembly, resource, name, file);
    }

    internal static string NormalizeDriver(string driver, string paramName)
    {
        ValidateSegment(driver, "Expected a database driver name.", paramName);
        return DatabaseOptions.NormalizeDriver(driver);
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

    private static void EnsureNoRootQueries(string queriesDirectory, string driver)
    {
        var fullRoot = Path.GetFullPath(queriesDirectory);
        if (CleanRoots.ContainsKey(fullRoot))
            return;
        if (Directory.Exists(fullRoot))
        {
            var misplaced = Directory.EnumerateFiles(fullRoot, "*", SearchOption.TopDirectoryOnly)
                .Where(static path => path.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
                .Select(Path.GetFileName)
                .OfType<string>()
                .Order(StringComparer.Ordinal)
                .ToArray();
            if (misplaced.Length > 0)
            {
                var target = Path.Combine(queriesDirectory, driver);
                throw new InvalidOperationException(
                    $"SQL query files must not be placed directly in '{queriesDirectory}': {string.Join(", ", misplaced)}. Move them to '{target}'.");
            }
            CleanRoots.TryAdd(fullRoot, 0);
        }
    }

    private static void EnsureLowercaseSqlExtensions(string driverDir)
    {
        var fullDriverDir = Path.GetFullPath(driverDir);
        if (CleanDriverDirs.ContainsKey(fullDriverDir) || !Directory.Exists(fullDriverDir))
            return;
        var wrongCase = Directory.EnumerateFiles(fullDriverDir, "*", SearchOption.TopDirectoryOnly)
            .Where(static path => path.EndsWith(".sql", StringComparison.OrdinalIgnoreCase)
                && !path.EndsWith(".sql", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .OfType<string>()
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (wrongCase.Length > 0)
        {
            throw new InvalidOperationException(
                $"SQL query files in '{driverDir}' must use a lowercase '.sql' extension: {string.Join(", ", wrongCase)}.");
        }
        CleanDriverDirs.TryAdd(fullDriverDir, 0);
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
