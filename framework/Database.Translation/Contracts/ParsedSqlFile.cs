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
    IReadOnlyList<ParsedSqlStatement> DownStatements)
{
    /// <summary>Gets a value indicating whether the active target already has a handwritten version of this file.</summary>
    public bool IsHandwritten { get; init; }

    /// <summary>
    /// Gets the text of the handwritten migration for the active target, or <see langword="null"/> for other files. A handwritten migration
    /// without a source file has no statements, and <see cref="RelativePath"/> is the path of the handwritten file.
    /// </summary>
    public string? HandwrittenSql { get; init; }
}
