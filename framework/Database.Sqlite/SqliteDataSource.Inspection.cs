using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Microsoft.Data.Sqlite;
using System.Data.Common;

namespace Larasharp.Framework.Database;

public sealed partial class SqliteDataSource : IDeferredDatabase
{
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
            return Directory.Exists(path) || (File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly))
                ? "The database file is not writable." : null;
        }
    }

    bool IDeferredDatabase.Exists => DatabaseFileExists;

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
        var connection = new SqliteConnection(builder.ConnectionString);
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}
