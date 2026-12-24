using Larasharp.Framework.Database.Contracts;
using Microsoft.Data.Sqlite;
using System.Data.Common;

namespace Larasharp.Framework.Database;

internal sealed record SqliteConnectionSettings(
    string ConnectionString,
    string? CreateConnectionString,
    string? FilePath,
    string DisplayName,
    bool RequireExistingFile,
    bool IsReadOnly,
    bool ForeignKeys,
    string? JournalMode,
    int? BusyTimeoutMilliseconds,
    string? Synchronous)
{
    private static readonly string[] ValidJournalModes = ["DELETE", "TRUNCATE", "PERSIST", "MEMORY", "WAL", "OFF"];
    private static readonly string[] ValidSynchronousModes = ["OFF", "NORMAL", "FULL", "EXTRA"];

    internal static SqliteConnectionSettings Resolve(DatabaseConnectionOptions options)
    {
        var journalMode = NormalizeMode(options.JournalMode, ValidJournalModes, "DB_JOURNAL_MODE");
        var synchronous = NormalizeMode(options.Synchronous, ValidSynchronousModes, "DB_SYNCHRONOUS");
        if (options.BusyTimeoutMilliseconds is < 0)
            throw new InvalidDataException("DB_BUSY_TIMEOUT");
        if (options.CommandTimeoutSeconds is < 0)
            throw new InvalidDataException("DB_TIMEOUT");

        return !string.IsNullOrWhiteSpace(options.ConnectionString)
            ? FromConnectionString(options, journalMode, synchronous)
            : FromDatabasePath(options, journalMode, synchronous);
    }

    private static SqliteConnectionSettings FromDatabasePath(
        DatabaseConnectionOptions options,
        string? journalMode,
        string? synchronous)
    {
        if (string.IsNullOrWhiteSpace(options.Database))
            throw new InvalidDataException("DB_DATABASE");
        if (IsMemoryDataSource(options.Database))
            return ForMemory(options, journalMode, synchronous, template: null);

        var resolvedPath = ResolveFilePath(options.Database, options.BasePath);
        var runtimeBuilder = new SqliteConnectionStringBuilder
        {
            DataSource = resolvedPath,
            Mode = SqliteOpenMode.ReadWrite,
            ForeignKeys = options.ForeignKeys,
            Pooling = true,
        };
        ApplyDefaultTimeout(runtimeBuilder, options);
        return BuildFileSettings(runtimeBuilder, resolvedPath, options.Database, options, journalMode, synchronous);
    }

    private static SqliteConnectionSettings FromConnectionString(
        DatabaseConnectionOptions options,
        string? journalMode,
        string? synchronous)
    {
        var parsed = new SqliteConnectionStringBuilder(options.ConnectionString);
        parsed.ForeignKeys ??= options.ForeignKeys;
        ApplyDefaultTimeout(parsed, options);

        if (parsed.Mode == SqliteOpenMode.Memory || IsMemoryDataSource(parsed.DataSource))
            return ForMemory(options, journalMode, synchronous, parsed);
        if (string.IsNullOrWhiteSpace(parsed.DataSource))
            throw new InvalidDataException("DB_DATABASE");
        if (!HasExplicitMode(options.ConnectionString!))
            parsed.Mode = SqliteOpenMode.ReadWrite;

        var display = parsed.DataSource;
        var resolvedPath = ResolveFilePath(display, options.BasePath);
        parsed.DataSource = resolvedPath;
        return BuildFileSettings(parsed, resolvedPath, display, options, journalMode, synchronous);
    }

    private static SqliteConnectionSettings BuildFileSettings(
        SqliteConnectionStringBuilder builder,
        string resolvedPath,
        string rawDisplay,
        DatabaseConnectionOptions options,
        string? journalMode,
        string? synchronous)
    {
        var isReadOnly = builder.Mode == SqliteOpenMode.ReadOnly;
        var createConnectionString = isReadOnly
            ? null
            : new SqliteConnectionStringBuilder(builder.ConnectionString) { Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ConnectionString;

        return new(
            builder.ConnectionString,
            createConnectionString,
            resolvedPath,
            SanitizeDisplayName(rawDisplay),
            RequireExistingFile: builder.Mode is SqliteOpenMode.ReadWrite or SqliteOpenMode.ReadOnly,
            isReadOnly,
            builder.ForeignKeys ?? options.ForeignKeys,
            isReadOnly ? null : journalMode ?? "WAL",
            ResolveEffectiveBusyTimeout(options),
            isReadOnly ? null : synchronous);
    }

    private static SqliteConnectionSettings ForMemory(
        DatabaseConnectionOptions options,
        string? journalMode,
        string? synchronous,
        SqliteConnectionStringBuilder? template)
    {
        var builder = template is null
            ? new SqliteConnectionStringBuilder()
            : new SqliteConnectionStringBuilder(template.ConnectionString);
        builder.DataSource = $"larasharp_mem_{Guid.NewGuid():N}";
        builder.Mode = SqliteOpenMode.Memory;
        builder.Cache = SqliteCacheMode.Shared;
        builder.Pooling = true;
        builder.ForeignKeys ??= options.ForeignKeys;
        ApplyDefaultTimeout(builder, options);

        return new(
            builder.ConnectionString,
            CreateConnectionString: null,
            FilePath: null,
            DisplayName: ":memory:",
            RequireExistingFile: false,
            IsReadOnly: false,
            builder.ForeignKeys ?? options.ForeignKeys,
            string.Equals(journalMode, "WAL", StringComparison.OrdinalIgnoreCase) ? null : journalMode,
            ResolveEffectiveBusyTimeout(options),
            synchronous);
    }

    private static bool IsMemoryDataSource(string? dataSource) =>
        string.Equals(dataSource?.Trim(), ":memory:", StringComparison.OrdinalIgnoreCase);

    private static bool HasExplicitMode(string connectionString) =>
        new DbConnectionStringBuilder { ConnectionString = connectionString }.ContainsKey("Mode");

    private static int? ResolveEffectiveBusyTimeout(DatabaseConnectionOptions options)
    {
        if (options.BusyTimeoutMilliseconds is not { } busyMs)
            return null;
        if (options.CommandTimeoutSeconds is > 0)
        {
            var commandMs = (long)options.CommandTimeoutSeconds.Value * 1000;
            return (int)Math.Min(busyMs, commandMs);
        }
        return busyMs;
    }

    private static void ApplyDefaultTimeout(SqliteConnectionStringBuilder builder, DatabaseConnectionOptions options)
    {
        if (options.BusyTimeoutMilliseconds is not null)
        {
            // PRAGMA busy_timeout handles lock waiting inside SQLite; setting DefaultTimeout = 1
            // stops Microsoft.Data.Sqlite from running a second full busy_timeout retry cycle.
            builder.DefaultTimeout = 1;
            return;
        }
        if (options.CommandTimeoutSeconds is { } effective)
            builder.DefaultTimeout = effective;
    }

    private static string SanitizeDisplayName(string raw) =>
        Path.IsPathRooted(raw) ? Path.GetFileName(raw) : raw;

    private static string ResolveFilePath(string path, string? basePath)
    {
        if (Path.IsPathRooted(path))
            return Path.GetFullPath(path);
        var root = string.IsNullOrWhiteSpace(basePath) ? Directory.GetCurrentDirectory() : basePath;
        return Path.GetFullPath(Path.Combine(root, path));
    }

    private static string? NormalizeMode(string? value, string[] allowed, string key)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var matched = allowed.FirstOrDefault(mode => string.Equals(mode, value.Trim(), StringComparison.OrdinalIgnoreCase));
        return matched ?? throw new InvalidDataException(key);
    }
}
