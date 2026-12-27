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
        return Open(central, target.Database);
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
    internal static SqliteConnectionOptions OutsideTransactions(SqliteConnectionOptions options, string purpose)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        // Each data source for memory opens a database of its own, so a new name is enough there.
        return SqliteConnectionSettings.Resolve(options).FilePath is { } path
            ? Open(options, Path.ChangeExtension(path, purpose + Extension)) with { Name = $"{options.Name}:{purpose}" }
            : options with { Name = $"{options.Name}:{purpose}" };
    }

    /// <summary>Accepts the path of the file, and also its name without the extension.</summary>
    internal static bool IsMissingDatabase(Exception error, string database)
    {
        var file = Path.GetFileName(database);
        return error is FileNotFoundException
            && (error.Message.Contains($"'{file}'", StringComparison.Ordinal) || error.Message.Contains($"'{file}{Extension}'", StringComparison.Ordinal));
    }

    private static SqliteConnectionOptions Open(SqliteConnectionOptions options, string database) => options with
    {
        Database = database,
        ConnectionString = string.IsNullOrWhiteSpace(options.ConnectionString)
            ? null
            : new SqliteConnectionStringBuilder(options.ConnectionString) { DataSource = database }.ConnectionString,
    };
}
