using PgSqlParser;

namespace Larasharp.Framework.Database.Contracts;

/// <summary>A single parsed PostgreSQL statement with source location, parameters, and skip directives.</summary>
public sealed record ParsedSqlStatement(
    RawStmt RawStmt,
    int StartLine,
    IReadOnlyDictionary<int, string> NamedParameters,
    IReadOnlyDictionary<string, string> SkipDirectives);
