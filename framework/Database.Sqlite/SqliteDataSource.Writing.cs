using Larasharp.Framework.Database.Contracts;
using Microsoft.Data.Sqlite;
using System.Data.Common;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Database;

public sealed partial class SqliteDataSource
{
    private static readonly TimeSpan LookAgain = TimeSpan.FromMilliseconds(1);

    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed",
        Justification = "A write that its caller no longer waits for can end after the disposal. No wait handle is allocated.")]
    private readonly SemaphoreSlim writers = new(1, 1);

    /// <remarks>
    /// SQLite gives a lock to whoever asks at the right moment. Microsoft.Data.Sqlite sleeps 150 ms between two attempts and the busy timeout of
    /// SQLite up to 100 ms, so beside a process with many short writes an unlucky writer can wait for seconds. Here one writer per process
    /// asks every millisecond, and the others wait behind it without a connection or a thread.
    /// </remarks>
    async Task IDeferredDatabase.WriteInTurnAsync(
        Func<CancellationToken, ValueTask<DbConnection>> open, Func<DbConnection, Task> write, TimeSpan? limit, CancellationToken cancellationToken)
    {
        await writers.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = (SqliteConnection)await open(cancellationToken).ConfigureAwait(false);
            await using (connection.ConfigureAwait(false))
                await WriteAsync(connection, write, limit ?? LockLimit(connection), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            writers.Release();
        }
    }

    private static async Task WriteAsync(SqliteConnection connection, Func<DbConnection, Task> write, TimeSpan limit, CancellationToken cancellationToken)
    {
        // The next use of a pooled connection sets its own busy timeout again.
        _ = SQLitePCL.raw.sqlite3_busy_timeout(connection.Handle, 0);
        await WhenUnlockedAsync(connection, "BEGIN IMMEDIATE", limit, cancellationToken).ConfigureAwait(false);
        try
        {
            await write(connection).ConfigureAwait(false);
            // Without a write-ahead log, readers can hold up the end of a write as well.
            await WhenUnlockedAsync(connection, "COMMIT", limit, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (HasOpenTransaction(connection))
                _ = SQLitePCL.raw.sqlite3_exec(connection.Handle, "ROLLBACK");
        }
    }

    /// <summary>Gets the wait for one lock from the settings. Zero seconds means no limit, as in Microsoft.Data.Sqlite.</summary>
    private TimeSpan LockLimit(SqliteConnection connection) =>
        settings.BusyTimeoutMilliseconds is { } milliseconds ? TimeSpan.FromMilliseconds(milliseconds)
        : connection.DefaultTimeout == 0 ? TimeSpan.MaxValue
        : TimeSpan.FromSeconds(connection.DefaultTimeout);

    private static async Task WhenUnlockedAsync(SqliteConnection connection, string sql, TimeSpan limit, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = SQLitePCL.raw.sqlite3_exec(connection.Handle, sql);
            if ((result & 0xFF) is not (SQLitePCL.raw.SQLITE_BUSY or SQLitePCL.raw.SQLITE_LOCKED) || Stopwatch.GetElapsedTime(started) >= limit)
            {
                SqliteException.ThrowExceptionForRC(result, connection.Handle);
                return;
            }
            await Task.Delay(LookAgain, cancellationToken).ConfigureAwait(false);
        }
    }
}
