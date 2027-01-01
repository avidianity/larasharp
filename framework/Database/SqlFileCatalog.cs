using System.Collections.Concurrent;
using System.Reflection;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Database;

/// <summary>Caches the SQL files of the application on disk, and the SQL files that a package embeds.</summary>
public static class SqlFileCatalog
{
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
        var file = Path.Combine(driverDir, fileName);
        AssetReadObserver.Notify(file);
        if (TryReadCachedDisk(file, out var cached))
            return cached;
        if (File.Exists(file))
        {
            if (!OperatingSystem.IsLinux())
                SqlDialectDirectory.EnsureExactQueryFileCase(driverDir, fileName);
            return ReadDisk(file);
        }
        SqlDialectDirectory.EnsureExactQueryFileCase(driverDir, fileName);
        throw MigrationFailure.MarkSafe(new FileNotFoundException(
            $"SQL query '{name}' was not found at '{file}'. "
            + "If the file exists in your source tree, the project file must copy 'database/queries/**/*.sql' to the output directory.", file));
    }

    /// <summary>Validates and normalizes a driver folder name.</summary>
    public static string NormalizeDriver(string driver, string paramName)
    {
        ValidateSegment(driver, "Expected a database driver name.", paramName);
        return DatabaseOptions.NormalizeDriverName(driver);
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

    private static bool TryReadCachedDisk(string file, out string content)
    {
        if (!Disk.TryGetValue(file, out var cached))
        {
            content = "";
            return false;
        }
        var info = new FileInfo(file);
        if (!info.Exists)
        {
            Disk.TryRemove(file, out _);
            content = "";
            return false;
        }
        if (cached.Ticks == info.LastWriteTimeUtc.Ticks && cached.Length == info.Length)
        {
            content = cached.Content;
            return true;
        }
        content = File.ReadAllText(file);
        Disk[file] = new(info.LastWriteTimeUtc.Ticks, info.Length, content);
        return true;
    }

    private static string ReadDisk(string file)
    {
        var info = new FileInfo(file);
        var content = File.ReadAllText(file);
        Disk[file] = new(info.LastWriteTimeUtc.Ticks, info.Length, content);
        return content;
    }

    internal static string ReadEmbedded(Assembly assembly, string resource)
    {
        if (Embedded.TryGetValue((assembly, resource), out var cached))
            return cached;
        using var stream = assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Missing embedded resource {resource}.");
        using var reader = new StreamReader(stream);
        var content = reader.ReadToEnd();
        return Embedded.GetOrAdd((assembly, resource), content);
    }

    private readonly record struct CachedFile(long Ticks, long Length, string Content);
}
