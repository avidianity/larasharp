using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database.Contracts;
using Microsoft.Data.Sqlite;

namespace Larasharp.Framework.Database;

/// <summary>Opens, creates and recognizes other database files. The name of a database is the path of its file.</summary>
internal static class SqliteServer
{
    private const string Extension = ".sqlite";

    /// <summary>A file has no server, no login and no pool limit, so only the name of the target counts.</summary>
    internal static SqliteConnectionOptions ForDatabase(SqliteConnectionOptions central, DatabaseTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(target.Database);
        return Open(central, PathOf(central, target.Database));
    }

    internal static void CreateIfMissing(SqliteConnectionOptions central, DatabaseTarget target)
    {
        using var source = SqliteDataSource.Create(ForDatabase(central, target));
        source.EnsureDatabaseFileExists();
    }

    /// <summary>
    /// SQLite has one writer at a time, so a write beside an open transaction needs a file of its own. It lies beside the central file and has
    /// the purpose in its name, such as <c>app.cache.sqlite</c>.
    /// </summary>
    /// <remarks>The first write connection creates the file, because <c>migrate</c> knows only the central one.</remarks>
    internal static SqliteConnectionOptions OutsideTransactions(SqliteConnectionOptions options, string purpose)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        var separate = options with { Name = $"{options.Name}:{purpose}" };
        var central = SqliteConnectionSettings.Resolve(options);
        // Each data source for memory opens a database of its own, so a new name is enough there.
        if (central.FilePath is not { } path)
            return separate;
        var beside = Open(separate, Path.ChangeExtension(path, purpose + Extension));
        return central.IsReadOnly
            ? beside
            : beside with
            {
                ModeSource = path,
                ConnectionString = new SqliteConnectionStringBuilder(beside.ConnectionString)
                {
                    DataSource = beside.Database,
                    Mode = SqliteOpenMode.ReadWriteCreate,
                }.ConnectionString,
            };
    }

    /// <summary>Accepts the path of the file, and also its name without the extension.</summary>
    internal static bool IsMissingDatabase(Exception error, string database)
    {
        if (error is not FileNotFoundException || string.IsNullOrWhiteSpace(database))
            return false;
        var file = Path.GetFileName(database);
        var withExtension = file.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) ? file : file + Extension;
        var message = error.Message;
        return MatchesName(message, file) || MatchesName(message, withExtension);
    }

    private static bool MatchesName(string message, string name) =>
        message.Contains($"'{name}'", StringComparison.Ordinal)
        || message.Contains($"/{name}'", StringComparison.Ordinal)
        || message.Contains($"\\{name}'", StringComparison.Ordinal);

    private static string PathOf(SqliteConnectionOptions central, string database)
    {
        if (Path.IsPathRooted(database)
            || database.Contains(Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || database.Contains(Path.AltDirectorySeparatorChar, StringComparison.Ordinal)
            || database.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
            return database;
        if (string.IsNullOrWhiteSpace(central.DatabaseDirectory))
            throw SettingsError.Of("DB_SQLITE_DIR", "must not be empty.");
        var folder = Path.IsPathRooted(central.DatabaseDirectory) || string.IsNullOrWhiteSpace(central.BasePath)
            ? central.DatabaseDirectory
            : Path.Combine(central.BasePath, central.DatabaseDirectory);
        return Path.Combine(folder, database + Extension);
    }

    private static SqliteConnectionOptions Open(SqliteConnectionOptions options, string database) => options with
    {
        Database = database,
        ConnectionString = string.IsNullOrWhiteSpace(options.ConnectionString)
            ? null
            : new SqliteConnectionStringBuilder(options.ConnectionString) { DataSource = database }.ConnectionString,
    };
}
