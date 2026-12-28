using Larasharp.Framework.Database.Connections;
using Microsoft.Data.Sqlite;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Larasharp.Framework.Database;

/// <summary>Pooled <see cref="DbDataSource"/> for SQLite file and isolated in-memory databases.</summary>
public sealed partial class SqliteDataSource : DbDataSource
{
    private readonly SqliteConnectionSettings settings;
    private readonly Lock journalGate = new();
    private readonly SqliteConnection? memorySentinel;
    private bool permissionsApplied;
    private int journalInitialized;
    private int disposed;

    private SqliteDataSource(SqliteConnectionSettings settings, SqliteConnection? memorySentinel)
    {
        this.settings = settings;
        this.memorySentinel = memorySentinel;
    }

    public override string ConnectionString => settings.ConnectionString;

    internal const string DatabasePathKey = "Larasharp.DatabasePath";
    internal string? FilePath => settings.FilePath;
    internal bool DatabaseFileExists => settings.FilePath is null || File.Exists(settings.FilePath);
    internal SemaphoreSlim MigrationGate { get; } = new(1, 1);

    internal static SqliteDataSource Create(SqliteConnectionOptions options)
    {
        var resolved = SqliteConnectionSettings.Resolve(options);
        if (resolved.FilePath is not null)
            return new SqliteDataSource(resolved, memorySentinel: null) { ModeSource = options.ModeSource };

        var sentinel = new SqliteConnection(resolved.ConnectionString);
        try
        {
            sentinel.Open();
            return new SqliteDataSource(resolved, sentinel);
        }
        catch
        {
            sentinel.Dispose();
            throw;
        }
    }

    internal void EnsureDatabaseFileExists()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        if (settings.FilePath is null || settings.CreateConnectionString is null)
            return;
        var parent = Path.GetDirectoryName(settings.FilePath);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);
        using var connection = new SqliteConnection(settings.CreateConnectionString);
        connection.Open();
        ApplyPerConnectionPragmas(connection);
        EnsureJournalMode(connection);
    }

    protected override DbConnection CreateDbConnection()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        return new SqliteDriverConnection(settings.ConnectionString);
    }

    protected override DbConnection OpenDbConnection()
    {
        EnsureReadable();
        var connection = new SqliteDriverConnection(settings.ConnectionString);
        try
        {
            connection.Open();
            RollbackIfTransactionOpen(connection);
            ApplyPerConnectionPragmas(connection);
            EnsureJournalMode(connection);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    protected override async ValueTask<DbConnection> OpenDbConnectionAsync(CancellationToken cancellationToken = default)
    {
        EnsureReadable();
        var connection = new SqliteDriverConnection(settings.ConnectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await RollbackIfTransactionOpenAsync(connection, cancellationToken).ConfigureAwait(false);
            await ApplyPerConnectionPragmasAsync(connection, cancellationToken).ConfigureAwait(false);
            EnsureJournalMode(connection);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    internal static bool HasOpenTransaction(DbConnection connection) =>
        connection is SqliteConnection { State: System.Data.ConnectionState.Open, Handle: { } handle }
        && SQLitePCL.raw.sqlite3_get_autocommit(handle) == 0;

    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "Best-effort reset clears pool on failure so changed settings or transactions never leak.")]
    internal async Task ResetConnectionAsync(DbConnection connection)
    {
        if (connection is not SqliteConnection sqlite)
            return;
        try
        {
            if (sqlite.State != System.Data.ConnectionState.Open)
                return;
            await RollbackIfTransactionOpenAsync(sqlite, CancellationToken.None).ConfigureAwait(false);
            await ApplyPerConnectionPragmasAsync(sqlite, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            SqliteConnection.ClearPool(sqlite);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;
        if (disposing)
        {
            memorySentinel?.Dispose();
            ClearPool();
            MigrationGate.Dispose();
        }
        base.Dispose(disposing);
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;
        if (memorySentinel is not null)
            await memorySentinel.DisposeAsync().ConfigureAwait(false);
        ClearPool();
        MigrationGate.Dispose();
        await base.DisposeAsyncCore().ConfigureAwait(false);
    }

    internal void EnsureReadable()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        if (!OperatingSystem.IsWindows() && ModeSource is { } source && !Volatile.Read(ref permissionsApplied) && settings.FilePath is { } path)
        {
            lock (journalGate)
            {
                if (!permissionsApplied)
                {
                    MatchPermissions(source, path);
                    Volatile.Write(ref permissionsApplied, true);
                }
            }
        }
        if (settings.RequireExistingFile && settings.FilePath is not null && IsMissingFile(settings.FilePath))
        {
            ClearPool();
            throw MigrationFailure.MarkSafe(
                new FileNotFoundException($"SQLite database file '{settings.DisplayName}' does not exist. Run 'migrate' to create it."));
        }
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static void MatchPermissions(string source, string path)
    {
        var mode = File.Exists(source) ? File.GetUnixFileMode(source) : UnixFileMode.UserRead | UnixFileMode.UserWrite;
        // Create the file before SQLite opens it so even the first journal inherits the intended permissions.
        // Leave an existing file closed, because closing it would also drop the locks that SQLite holds on it in this process.
        try
        {
            if (!File.Exists(path))
                new FileStream(path, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = mode }).Dispose();
        }
        catch (IOException) when (File.Exists(path))
        {
            // Another process created the file at the same time, and its SQLite can hold a lock on it already.
        }
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try
            {
                // Only the owner of a file may set its mode, and another user of the same group can share the file.
                if (File.GetUnixFileMode(path + suffix) != mode)
                    SqliteFileMode.Apply(path + suffix, mode, File.SetUnixFileMode);
            }
            catch (FileNotFoundException)
            {
                // The last connection removes these files.
            }
        }
    }

    private static bool IsMissingFile(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.Directory) != 0;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void RollbackIfTransactionOpen(SqliteConnection connection)
    {
        if (!HasOpenTransaction(connection))
            return;
        using var command = connection.CreateCommand();
        command.CommandText = "ROLLBACK;";
        command.ExecuteNonQuery();
    }

    private static async Task RollbackIfTransactionOpenAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        if (!HasOpenTransaction(connection))
            return;
        var command = connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.CommandText = "ROLLBACK;";
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Sets the journal mode of the file once. The connection has its busy timeout already, because this statement waits for locks.</summary>
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "PRAGMA journal_mode value is strictly validated against a fixed SQLite allowlist.")]
    private void EnsureJournalMode(SqliteConnection connection)
    {
        if (settings.JournalMode is null || Volatile.Read(ref journalInitialized) != 0)
            return;
        lock (journalGate)
        {
            if (Volatile.Read(ref journalInitialized) != 0)
                return;
            using var command = connection.CreateCommand();
            command.CommandText = $"PRAGMA journal_mode = {settings.JournalMode};";
            _ = command.ExecuteScalar();
            Volatile.Write(ref journalInitialized, 1);
        }
    }

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "PRAGMA values are strictly validated integers or fixed allowlist literals.")]
    private void ApplyPerConnectionPragmas(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = BuildPerConnectionPragmaSql();
        command.ExecuteNonQuery();
    }

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "PRAGMA values are strictly validated integers or fixed allowlist literals.")]
    private async Task ApplyPerConnectionPragmasAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.CommandText = BuildPerConnectionPragmaSql();
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private string BuildPerConnectionPragmaSql()
    {
        var builder = new StringBuilder(96);
        builder.Append(settings.ForeignKeys ? "PRAGMA foreign_keys = ON;" : "PRAGMA foreign_keys = OFF;");
        if (!settings.IsReadOnly)
            builder.Append(" PRAGMA query_only = OFF;");
        if (settings.BusyTimeoutMilliseconds is { } timeout)
            builder.Append(System.Globalization.CultureInfo.InvariantCulture, $" PRAGMA busy_timeout = {timeout};");
        if (settings.Synchronous is { } sync)
            builder.Append(System.Globalization.CultureInfo.InvariantCulture, $" PRAGMA synchronous = {sync};");
        return builder.ToString();
    }

    private void ClearPool()
    {
        using var handle = new SqliteConnection(settings.ConnectionString);
        SqliteConnection.ClearPool(handle);
    }
}
