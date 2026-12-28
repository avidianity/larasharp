using Larasharp.Framework.Database.Connections;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Microsoft.Data.Sqlite;
using System.Data.Common;

namespace Larasharp.Framework.Database;

public sealed partial class SqliteDataSource : IDeferredDatabase
{
    private string? ModeSource { get; init; }

    string? IDeferredDatabase.WriteProblem
    {
        get
        {
            if (settings.IsReadOnly)
                return "The database connection is read-only.";
            if (settings.FilePath is not { } path)
                return null;
            var parent = Path.GetDirectoryName(path);
            if (!Directory.Exists(parent))
                return "The database directory does not exist.";
            if (File.GetAttributes(parent).HasFlag(FileAttributes.ReadOnly))
                return "The database directory is not writable.";
            try
            {
                var attributes = ExistingAttributes(path);
                return attributes?.HasFlag(FileAttributes.ReadOnly) == true ? "The database file is not writable." : null;
            }
            catch (UnauthorizedAccessException)
            {
                return "The database file is inaccessible.";
            }
        }
    }

    private static FileAttributes? ExistingAttributes(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.Directory))
                throw new UnauthorizedAccessException("The database path is a directory.");
            return attributes;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    bool IDeferredDatabase.Exists
    {
        get
        {
            if (settings.FilePath is not { } path || ExistingAttributes(path) is not null)
                return true;
            // A pooled connection can still write to the unlinked file.
            lock (journalGate)
            {
                if (ExistingAttributes(path) is not null)
                    return true;
                ClearPool();
                Volatile.Write(ref permissionsApplied, false);
                Volatile.Write(ref journalInitialized, 0);
                return false;
            }
        }
    }

    bool IDeferredDatabase.IsMissingTable(DbException exception) => SqliteDatabaseDriver.MissingTable(exception);

    DbConnection IDeferredDatabase.OpenExisting(bool forReading)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        if (settings.FilePath is null)
            return OpenConnection();
        var builder = new SqliteConnectionStringBuilder(settings.ConnectionString)
        {
            Mode = forReading || settings.IsReadOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWrite,
            Pooling = false,
        };
        var connection = new SqliteDriverConnection(builder.ConnectionString);
        try
        {
            connection.Open();
            ApplyPerConnectionPragmas(connection);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}
