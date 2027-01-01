using Microsoft.Data.Sqlite;

namespace Larasharp.Framework.Testing.Runner.Tia;

internal sealed class TiaStore
{
    internal const string CurrentSchemaVersion = "3";

    private const string SchemaSql =
        """
        CREATE TABLE IF NOT EXISTS meta (
            key TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS files (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            path TEXT NOT NULL UNIQUE,
            sha256 TEXT NOT NULL,
            length INTEGER NOT NULL,
            mtime_ticks INTEGER NOT NULL
        );
        CREATE TABLE IF NOT EXISTS tests (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            unique_id TEXT NOT NULL UNIQUE,
            display_name TEXT NOT NULL,
            class_name TEXT NOT NULL,
            last_outcome INTEGER NOT NULL,
            touched_files BLOB NOT NULL,
            always_run INTEGER NOT NULL DEFAULT 0,
            assembly_name TEXT NOT NULL DEFAULT ''
        );
        CREATE TABLE IF NOT EXISTS file_dependents (
            file_id INTEGER PRIMARY KEY,
            dependent_tests BLOB NOT NULL
        );
        CREATE TABLE IF NOT EXISTS cctor_edges (
            declaring_file_id INTEGER NOT NULL,
            target_file_id INTEGER NOT NULL,
            PRIMARY KEY (declaring_file_id, target_file_id)
        );
        CREATE TABLE IF NOT EXISTS static_edges (
            source_file_id INTEGER NOT NULL,
            referencing_file_id INTEGER NOT NULL,
            PRIMARY KEY (source_file_id, referencing_file_id)
        );
        CREATE TABLE IF NOT EXISTS static_file_symbols (
            file_id INTEGER PRIMARY KEY,
            declared_symbols TEXT NOT NULL,
            referenced_symbols TEXT NOT NULL
        );
        """;

    internal TiaStore(string repoRoot, string? cacheDirectory = null)
    {
        var fullRepoRoot = Path.GetFullPath(repoRoot);
        DirectoryPath = string.IsNullOrWhiteSpace(cacheDirectory)
            ? Path.Combine(fullRepoRoot, ".larasharp", "tia")
            : Path.GetFullPath(cacheDirectory, fullRepoRoot);
        DatabasePath = Path.Combine(DirectoryPath, "tia.db");
        LockPath = Path.Combine(DirectoryPath, "tia.lock");
    }

    internal string DirectoryPath { get; }

    internal string DatabasePath { get; }

    internal string LockPath { get; }

    internal bool Exists => File.Exists(DatabasePath);

    internal void Reset()
    {
        if (!Directory.Exists(DirectoryPath))
            return;

        using var fileLock = TiaLockFile.Acquire(LockPath);
        SqliteConnection.ClearAllPools();
        DeleteIfExists(DatabasePath);
        DeleteIfExists(DatabasePath + "-wal");
        DeleteIfExists(DatabasePath + "-shm");
        foreach (var artifact in Directory.EnumerateFiles(DirectoryPath, "*.bin"))
            DeleteIfExists(artifact);
    }

    internal TiaStoreSnapshot LoadSnapshot()
    {
        if (!File.Exists(DatabasePath))
            return TiaStoreSnapshot.Empty;

        using var connection = OpenConnection(readOnly: true);
        var metadata = ReadMetadata(connection);
        if (!string.Equals(metadata.GetValueOrDefault("schema_version"), CurrentSchemaVersion, StringComparison.Ordinal))
            return TiaStoreSnapshot.Empty;

        var (filesByPath, filesById) = ReadFiles(connection);
        var testsByUniqueId = ReadTests(connection);
        var fileDependents = ReadFileDependents(connection);
        var cctorEdges = ReadCctorEdges(connection);
        var staticEdges = ReadStaticEdges(connection);
        var staticSymbols = ReadStaticFileSymbols(connection);
        return new TiaStoreSnapshot(metadata, filesByPath, filesById, testsByUniqueId, fileDependents, cctorEdges, staticEdges, staticSymbols);
    }

    internal void Commit(Action<TiaStoreWriter> mutate, bool rebuildDependents = true)
    {
        Directory.CreateDirectory(DirectoryPath);
        using var fileLock = TiaLockFile.Acquire(LockPath);
        using var connection = OpenConnection(readOnly: false);
        EnsureSchema(connection);
        ResetIfSchemaVersionMismatch(connection);

        using var transaction = connection.BeginTransaction();
        var writer = new TiaStoreWriter(connection, transaction);
        writer.SetMetadata("schema_version", CurrentSchemaVersion);
        mutate(writer);
        if (rebuildDependents)
            writer.RebuildFileDependents();

        transaction.Commit();
    }

    private SqliteConnection OpenConnection(bool readOnly)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        };
        var connection = new SqliteConnection(builder.ConnectionString);
        connection.Open();

        using var pragma = connection.CreateCommand();
        if (readOnly)
            pragma.CommandText = "PRAGMA busy_timeout = 5000;";
        else
            pragma.CommandText = "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL; PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;";
        pragma.ExecuteNonQuery();
        return connection;
    }

    private static void EnsureSchema(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = SchemaSql;
        command.ExecuteNonQuery();
    }

    private static void ResetIfSchemaVersionMismatch(SqliteConnection connection)
    {
        var metadata = ReadMetadata(connection);
        if (metadata.Count == 0
            || string.Equals(metadata.GetValueOrDefault("schema_version"), CurrentSchemaVersion, StringComparison.Ordinal))
        {
            return;
        }

        using var drop = connection.CreateCommand();
        drop.CommandText =
            """
            DROP TABLE IF EXISTS meta;
            DROP TABLE IF EXISTS files;
            DROP TABLE IF EXISTS tests;
            DROP TABLE IF EXISTS file_dependents;
            DROP TABLE IF EXISTS cctor_edges;
            DROP TABLE IF EXISTS static_edges;
            DROP TABLE IF EXISTS static_file_symbols;
            """;
        drop.ExecuteNonQuery();
        EnsureSchema(connection);
    }

    private static Dictionary<string, string> ReadMetadata(SqliteConnection connection)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT key, value FROM meta;";
        using var reader = command.ExecuteReader();
        while (reader.Read())
            result[reader.GetString(0)] = reader.GetString(1);
        return result;
    }

    private static (Dictionary<string, TiaFileRecord> ByPath, Dictionary<int, TiaFileRecord> ById) ReadFiles(SqliteConnection connection)
    {
        var byPath = new Dictionary<string, TiaFileRecord>(StringComparer.Ordinal);
        var byId = new Dictionary<int, TiaFileRecord>();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, path, sha256, length, mtime_ticks FROM files;";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var record = new TiaFileRecord(
                reader.GetInt32(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetInt64(3),
                reader.GetInt64(4));
            byPath[record.Path] = record;
            byId[record.Id] = record;
        }

        return (byPath, byId);
    }

    private static Dictionary<string, TiaTestRecord> ReadTests(SqliteConnection connection)
    {
        var result = new Dictionary<string, TiaTestRecord>(StringComparer.Ordinal);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, unique_id, display_name, class_name, last_outcome, touched_files, always_run, assembly_name FROM tests;";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var record = new TiaTestRecord(
                reader.GetInt32(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                (TiaTestOutcome)reader.GetInt32(4),
                TiaBitset.FromBytes((byte[])reader[5]),
                reader.GetInt32(6) != 0,
                reader.GetString(7));
            result[record.UniqueId] = record;
        }

        return result;
    }

    private static Dictionary<int, ulong[]> ReadFileDependents(SqliteConnection connection)
    {
        var result = new Dictionary<int, ulong[]>();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT file_id, dependent_tests FROM file_dependents;";
        using var reader = command.ExecuteReader();
        while (reader.Read())
            result[reader.GetInt32(0)] = TiaBitset.FromBytes((byte[])reader[1]);
        return result;
    }

    private static Dictionary<int, IReadOnlyList<int>> ReadCctorEdges(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT declaring_file_id, target_file_id FROM cctor_edges;";
        return ReadEdgeMap(command);
    }

    private static Dictionary<int, IReadOnlyList<int>> ReadStaticEdges(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT source_file_id, referencing_file_id FROM static_edges;";
        return ReadEdgeMap(command);
    }

    private static Dictionary<int, TiaStaticSymbols> ReadStaticFileSymbols(SqliteConnection connection)
    {
        var result = new Dictionary<int, TiaStaticSymbols>();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT file_id, declared_symbols, referenced_symbols FROM static_file_symbols;";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var fileId = reader.GetInt32(0);
            var declared = SplitLines(reader.GetString(1));
            var referenced = SplitLines(reader.GetString(2));
            result[fileId] = new TiaStaticSymbols(declared, referenced);
        }

        return result;
    }

    private static string[] SplitLines(string raw) =>
        string.IsNullOrEmpty(raw) ? [] : raw.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    private static Dictionary<int, IReadOnlyList<int>> ReadEdgeMap(SqliteCommand command)
    {
        var temp = new Dictionary<int, List<int>>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var from = reader.GetInt32(0);
            var to = reader.GetInt32(1);
            if (!temp.TryGetValue(from, out var list))
            {
                list = [];
                temp[from] = list;
            }

            list.Add(to);
        }

        return temp.ToDictionary(static pair => pair.Key, static pair => (IReadOnlyList<int>)pair.Value);
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
            File.Delete(path);
    }
}
