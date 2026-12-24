using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database.Contracts;
using System.Collections.Concurrent;
using System.Reflection;

namespace Larasharp.Framework.Database;

/// <summary>Caches named SQL files from disk overrides and embedded assembly resources.</summary>
public static class SqlFileCatalog
{
    private const string DefaultResourcePrefix = "Larasharp.Framework.Database.Queries.";
    private static readonly ConcurrentDictionary<(Assembly Assembly, string Resource), string> Embedded = new();
    private static readonly ConcurrentDictionary<string, CachedFile> Disk = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<(string Root, string Driver), byte> CleanRoots = new();
    private static readonly ConcurrentDictionary<string, byte> CleanDriverDirs = new(StringComparer.Ordinal);

    public static string Read(string queriesDirectory, string driver, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(driver);
        var normalizedDriver = NormalizeDriver(driver, nameof(driver));
        ValidateSegment(name, "Expected a query name.", nameof(name));
        EnsureCleanRoot(queriesDirectory, normalizedDriver);
        var driverDir = Path.Combine(queriesDirectory, normalizedDriver);
        EnsureCleanDriverDir(driverDir);
        var fileName = name + ".sql";
        SqlDialectDirectory.EnsureExactQueryFileCase(driverDir, fileName);
        var file = Path.Combine(driverDir, fileName);
        if (File.Exists(file))
            return ReadDisk(file);
        var resource = $"{DefaultResourcePrefix}{normalizedDriver}.{fileName}";
        return ReadEmbedded(typeof(SqlFileCatalog).Assembly, resource, name, file);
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

    private static void EnsureCleanRoot(string queriesDirectory, string driver)
    {
        var fullRoot = Path.GetFullPath(queriesDirectory);
        if (!Directory.Exists(fullRoot) || CleanRoots.ContainsKey((fullRoot, driver)))
            return;
        SqlDialectDirectory.EnsureCleanRoot(queriesDirectory, driver, "SQL query");
        CleanRoots.TryAdd((fullRoot, driver), 0);
    }

    private static void EnsureCleanDriverDir(string driverDir)
    {
        var fullDriverDir = Path.GetFullPath(driverDir);
        if (!Directory.Exists(fullDriverDir) || CleanDriverDirs.ContainsKey(fullDriverDir))
            return;
        SqlDialectDirectory.EnsureNoNestedSql(driverDir, "SQL query");
        SqlDialectDirectory.EnsureLowercaseSqlExtensions(driverDir);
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
                : MigrationFailure.MarkSafe(new FileNotFoundException($"SQL query '{name}' was not found.", file)));
        using var reader = new StreamReader(stream);
        var content = reader.ReadToEnd();
        return Embedded.GetOrAdd((assembly, resource), content);
    }

    private readonly record struct CachedFile(long Ticks, long Length, string Content);
}
