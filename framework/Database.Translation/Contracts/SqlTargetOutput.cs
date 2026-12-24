namespace Larasharp.Framework.Database.Contracts;

/// <summary>The translation result for one source file and one target dialect.</summary>
public sealed record SqlTargetOutput(
    ParsedSqlFile Source,
    string TargetName,
    string? RenderedBody,
    bool RequiresWithoutForeignKeys,
    IReadOnlyList<SqlTranslationDiagnostic> Diagnostics)
{
    /// <summary>Gets a value indicating whether translation succeeded without diagnostics.</summary>
    public bool Succeeded => Diagnostics.Count == 0 && RenderedBody is not null;
}
