using Larasharp.Framework.Database.Contracts;

namespace Larasharp.Framework.Database;

/// <summary>SQL for writes and reads, with optional inspection before the first write.</summary>
public sealed record SeparateSql(EmbeddedSql Write, EmbeddedSql Read, EmbeddedSql UpdateExisting, IDeferredDatabase? Storage);
