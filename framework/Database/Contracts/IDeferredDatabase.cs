using System.Data.Common;

namespace Larasharp.Framework.Database.Contracts;

/// <summary>A separate database whose owner creates its schema on the first write.</summary>
public interface IDeferredDatabase
{
    /// <summary>Gets whether the database exists, without opening it.</summary>
    bool Exists { get; }

    /// <summary>Opens the database without creating or configuring its files.</summary>
    DbConnection OpenExisting(bool forReading);

    /// <summary>
    /// Runs one write while no other connection writes. Writers of this process wait in line, and all of them wait until the other processes
    /// release the database.
    /// </summary>
    /// <param name="open">Opens the connection, once it is the turn of the caller.</param>
    /// <param name="write">Runs the statements. All of them count, or none when one fails.</param>
    /// <param name="limit">The longest wait for each lock of another process, or null for the limit of the connection.</param>
    /// <param name="cancellationToken">Stops the wait.</param>
    Task WriteInTurnAsync(
        Func<CancellationToken, ValueTask<DbConnection>> open, Func<DbConnection, Task> write, TimeSpan? limit, CancellationToken cancellationToken);

    /// <summary>Recognizes an operation on a table that has not been created yet.</summary>
    bool IsMissingTable(DbException exception);

    /// <summary>Gets the reason the database cannot be written, or null when no problem is apparent.</summary>
    string? WriteProblem { get; }
}
