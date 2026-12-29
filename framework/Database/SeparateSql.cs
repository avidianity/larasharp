using Larasharp.Framework.Database.Contracts;

namespace Larasharp.Framework.Database;

/// <summary>SQL for writes and reads, with optional inspection before the first write.</summary>
/// <param name="Write">
/// Writes, and creates the database when it does not exist. On a database that is a <see cref="IDeferredDatabase"/>, each file runs in its own
/// transaction when it is its turn, so a file must not contain one, and the reader of a row must not start another write.
/// </param>
/// <param name="Read">Reads without creating the database.</param>
/// <param name="Direct">Runs a file as it is, without a turn or a transaction, and creates the database when it does not exist.</param>
/// <param name="UpdateExisting">Writes like <paramref name="Write"/>, but without creating the database.</param>
/// <param name="Storage">Inspects the database, or null when it needs no inspection.</param>
public sealed record SeparateSql(
    EmbeddedSql Write, EmbeddedSql Read, EmbeddedSql Direct, EmbeddedSql UpdateExisting, IDeferredDatabase? Storage);
