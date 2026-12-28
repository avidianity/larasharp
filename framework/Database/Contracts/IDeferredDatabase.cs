using System.Data.Common;

namespace Larasharp.Framework.Database.Contracts;

/// <summary>A separate database whose owner creates its schema on the first write.</summary>
public interface IDeferredDatabase
{
    /// <summary>Gets whether the database exists, without opening it.</summary>
    bool Exists { get; }

    /// <summary>Opens the database without creating or configuring its files.</summary>
    DbConnection OpenExisting(bool forReading);

    /// <summary>Recognizes an operation on a table that has not been created yet.</summary>
    bool IsMissingTable(DbException exception);

    /// <summary>Gets the reason the database cannot be written, or null when no problem is apparent.</summary>
    string? WriteProblem { get; }
}
