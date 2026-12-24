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
    private static readonly ConcurrentDictionary<(string DriverDir, string FileName), long> CleanMissingFiles = new();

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
        if (TryReadCachedDisk(file, out var cached))
            return cached;
        if (File.Exists(file))
        {
            if (!OperatingSystem.IsLinux())
                SqlDialectDirectory.EnsureExactQueryFileCase(driverDir, fileName);
            return ReadDisk(file);
        }
        EnsureMissingFileCase(driverDir, fileName);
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

    private static void EnsureMissingFileCase(string driverDir, string fileName)
    {
        var fullDriverDir = Path.GetFullPath(driverDir);
        if (!Directory.Exists(fullDriverDir))
            return;
        var ticks = Directory.GetLastWriteTimeUtc(fullDriverDir).Ticks;
        var key = (fullDriverDir, fileName);
        if (CleanMissingFiles.TryGetValue(key, out var cachedTicks) && cachedTicks == ticks)
            return;
        SqlDialectDirectory.EnsureExactQueryFileCase(driverDir, fileName);
        CleanMissingFiles[key] = ticks;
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

    internal static string ReadEmbedded(Assembly assembly, string resource, string name, string? file = null)
    {
        if (Embedded.TryGetValue((assembly, resource), out var cached))
            return cached;
        using var stream = assembly.GetManifestResourceStream(resource)
            ?? throw (file is null
                ? new InvalidOperationException($"Missing embedded resource {resource}.")
                : MigrationFailure.MarkSafe(new FileNotFoundException(
                    $"SQL query '{name}' was not found at '{file}'. "
                    + "If the file exists in your source tree, the project file must copy 'database/queries/**/*.sql' to the output directory.", file)));
        using var reader = new StreamReader(stream);
        var content = reader.ReadToEnd();
        return Embedded.GetOrAdd((assembly, resource), content);
    }

    private readonly record struct CachedFile(long Ticks, long Length, string Content);
}
