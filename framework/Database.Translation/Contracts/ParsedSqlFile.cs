namespace Larasharp.Framework.Database.Contracts;

/// <summary>A PostgreSQL migration or query file parsed once for translation to one or more targets.</summary>
public sealed record ParsedSqlFile(
    string RelativePath,
    string FileName,
    SqlFileKind Kind,
    string SourceDriver,
    string SourceHash,
    bool HasMigrationMarkers,
    bool NoTransaction,
    bool WithoutForeignKeys,
    IReadOnlyList<ParsedSqlStatement> UpStatements,
    IReadOnlyList<ParsedSqlStatement> DownStatements);
