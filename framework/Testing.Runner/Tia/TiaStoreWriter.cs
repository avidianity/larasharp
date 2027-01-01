using Microsoft.Data.Sqlite;

namespace Larasharp.Framework.Testing.Runner.Tia;

internal sealed class TiaStoreWriter(SqliteConnection connection, SqliteTransaction transaction)
{
    internal void SetMetadata(string key, string value)
    {
        using var command = CreateCommand();
        command.CommandText = "INSERT INTO meta (key, value) VALUES ($key, $value) ON CONFLICT(key) DO UPDATE SET value = excluded.value;";
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value);
        command.ExecuteNonQuery();
    }

    internal int UpsertFile(string path, string sha256, long length, long lastWriteUtcTicks)
    {
        using var upsert = CreateCommand();
        upsert.CommandText =
            """
            INSERT INTO files (path, sha256, length, mtime_ticks)
            VALUES ($path, $sha256, $length, $mtime)
            ON CONFLICT(path) DO UPDATE SET
                sha256 = excluded.sha256,
                length = excluded.length,
                mtime_ticks = excluded.mtime_ticks;
            """;
        upsert.Parameters.AddWithValue("$path", path);
        upsert.Parameters.AddWithValue("$sha256", sha256);
        upsert.Parameters.AddWithValue("$length", length);
        upsert.Parameters.AddWithValue("$mtime", lastWriteUtcTicks);
        upsert.ExecuteNonQuery();

        using var lookup = CreateCommand();
        lookup.CommandText = "SELECT id FROM files WHERE path = $path;";
        lookup.Parameters.AddWithValue("$path", path);
        return Convert.ToInt32(lookup.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    internal void DeleteFile(string path)
    {
        using var command = CreateCommand();
        command.CommandText = "DELETE FROM files WHERE path = $path;";
        command.Parameters.AddWithValue("$path", path);
        command.ExecuteNonQuery();
    }

    internal int UpsertTest(
        string uniqueId,
        string displayName,
        string className,
        TiaTestOutcome outcome,
        ReadOnlySpan<ulong> touchedFiles,
        bool alwaysRun,
        string assemblyName = "")
    {
        using var upsert = CreateCommand();
        upsert.CommandText =
            """
            INSERT INTO tests (unique_id, display_name, class_name, last_outcome, touched_files, always_run, assembly_name)
            VALUES ($uid, $display, $class, $outcome, $touched, $always, $assembly)
            ON CONFLICT(unique_id) DO UPDATE SET
                display_name = excluded.display_name,
                class_name = excluded.class_name,
                last_outcome = excluded.last_outcome,
                touched_files = excluded.touched_files,
                always_run = excluded.always_run,
                assembly_name = excluded.assembly_name;
            """;
        upsert.Parameters.AddWithValue("$uid", uniqueId);
        upsert.Parameters.AddWithValue("$display", displayName);
        upsert.Parameters.AddWithValue("$class", className);
        upsert.Parameters.AddWithValue("$outcome", (int)outcome);
        upsert.Parameters.AddWithValue("$touched", TiaBitset.ToBytes(touchedFiles));
        upsert.Parameters.AddWithValue("$always", alwaysRun ? 1 : 0);
        upsert.Parameters.AddWithValue("$assembly", assemblyName);
        upsert.ExecuteNonQuery();

        using var lookup = CreateCommand();
        lookup.CommandText = "SELECT id FROM tests WHERE unique_id = $uid;";
        lookup.Parameters.AddWithValue("$uid", uniqueId);
        return Convert.ToInt32(lookup.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    internal void DeleteTests(IEnumerable<string> uniqueIds)
    {
        using var command = CreateCommand();
        command.CommandText = "DELETE FROM tests WHERE unique_id = $uid;";
        var parameter = command.Parameters.Add("$uid", SqliteType.Text);
        foreach (var uniqueId in uniqueIds)
        {
            parameter.Value = uniqueId;
            command.ExecuteNonQuery();
        }
    }

    internal void ReplaceCctorEdges(int declaringFileId, IEnumerable<int> targetFileIds)
    {
        using var delete = CreateCommand();
        delete.CommandText = "DELETE FROM cctor_edges WHERE declaring_file_id = $decl;";
        delete.Parameters.AddWithValue("$decl", declaringFileId);
        delete.ExecuteNonQuery();

        using var insert = CreateCommand();
        insert.CommandText = "INSERT OR IGNORE INTO cctor_edges (declaring_file_id, target_file_id) VALUES ($decl, $target);";
        var declParam = insert.Parameters.Add("$decl", SqliteType.Integer);
        var targetParam = insert.Parameters.Add("$target", SqliteType.Integer);
        declParam.Value = declaringFileId;
        foreach (var targetId in targetFileIds)
        {
            targetParam.Value = targetId;
            insert.ExecuteNonQuery();
        }
    }

    internal void ReplaceStaticEdgesForSource(int sourceFileId, IEnumerable<int> referencingFileIds)
    {
        using var delete = CreateCommand();
        delete.CommandText = "DELETE FROM static_edges WHERE source_file_id = $src;";
        delete.Parameters.AddWithValue("$src", sourceFileId);
        delete.ExecuteNonQuery();

        using var insert = CreateCommand();
        insert.CommandText = "INSERT OR IGNORE INTO static_edges (source_file_id, referencing_file_id) VALUES ($src, $ref);";
        var srcParam = insert.Parameters.Add("$src", SqliteType.Integer);
        var refParam = insert.Parameters.Add("$ref", SqliteType.Integer);
        srcParam.Value = sourceFileId;
        foreach (var refId in referencingFileIds)
        {
            refParam.Value = refId;
            insert.ExecuteNonQuery();
        }
    }

    internal Dictionary<int, string> ListCSharpFiles()
    {
        var result = new Dictionary<int, string>();
        using var command = CreateCommand();
        command.CommandText = "SELECT id, path FROM files WHERE path LIKE '%.cs';";
        using var reader = command.ExecuteReader();
        while (reader.Read())
            result[reader.GetInt32(0)] = reader.GetString(1);
        return result;
    }

    internal void UpsertStaticFileSymbols(int fileId, TiaStaticSymbols symbols)
    {
        using var command = CreateCommand();
        command.CommandText =
            """
            INSERT INTO static_file_symbols (file_id, declared_symbols, referenced_symbols)
            VALUES ($fileId, $declared, $referenced)
            ON CONFLICT(file_id) DO UPDATE SET
                declared_symbols = excluded.declared_symbols,
                referenced_symbols = excluded.referenced_symbols;
            """;
        command.Parameters.AddWithValue("$fileId", fileId);
        command.Parameters.AddWithValue("$declared", string.Join('\n', symbols.DeclaredSymbols));
        command.Parameters.AddWithValue("$referenced", string.Join('\n', symbols.ReferencedSymbols));
        command.ExecuteNonQuery();
    }

    internal void DeleteStaticFileSymbols(IEnumerable<int> fileIds)
    {
        using var command = CreateCommand();
        command.CommandText = "DELETE FROM static_file_symbols WHERE file_id = $fileId;";
        var param = command.Parameters.Add("$fileId", SqliteType.Integer);
        foreach (var fileId in fileIds)
        {
            param.Value = fileId;
            command.ExecuteNonQuery();
        }
    }

    internal void ReplaceAllStaticEdges(IEnumerable<(int SourceFileId, int ReferencingFileId)> edges)
    {
        using (var clear = CreateCommand())
        {
            clear.CommandText = "DELETE FROM static_edges;";
            clear.ExecuteNonQuery();
        }

        using var insert = CreateCommand();
        insert.CommandText = "INSERT OR IGNORE INTO static_edges (source_file_id, referencing_file_id) VALUES ($src, $ref);";
        var srcParam = insert.Parameters.Add("$src", SqliteType.Integer);
        var refParam = insert.Parameters.Add("$ref", SqliteType.Integer);
        foreach (var (sourceFileId, referencingFileId) in edges)
        {
            srcParam.Value = sourceFileId;
            refParam.Value = referencingFileId;
            insert.ExecuteNonQuery();
        }
    }

    internal void RebuildFileDependents()
    {
        var inverted = new Dictionary<int, ulong[]>();
        using (var select = CreateCommand())
        {
            select.CommandText = "SELECT id, touched_files FROM tests;";
            using var reader = select.ExecuteReader();
            while (reader.Read())
            {
                var testId = reader.GetInt32(0);
                var blob = (byte[])reader[1];
                var touched = TiaBitset.FromBytes(blob);
                foreach (var fileId in TiaBitset.EnumerateSetBits(touched))
                {
                    inverted.TryGetValue(fileId, out var existing);
                    inverted[fileId] = TiaBitset.SetBit(existing ?? [], testId);
                }
            }
        }

        using (var clear = CreateCommand())
        {
            clear.CommandText = "DELETE FROM file_dependents;";
            clear.ExecuteNonQuery();
        }

        using var insert = CreateCommand();
        insert.CommandText = "INSERT INTO file_dependents (file_id, dependent_tests) VALUES ($fileId, $tests);";
        var fileIdParam = insert.Parameters.Add("$fileId", SqliteType.Integer);
        var testsParam = insert.Parameters.Add("$tests", SqliteType.Blob);
        foreach (var (fileId, testBits) in inverted)
        {
            fileIdParam.Value = fileId;
            testsParam.Value = TiaBitset.ToBytes(testBits);
            insert.ExecuteNonQuery();
        }
    }

    private SqliteCommand CreateCommand()
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        return command;
    }
}
