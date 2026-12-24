namespace Larasharp.Framework.Database.Contracts;

/// <summary>Aggregates the outcome of a translation or check run across all targets.</summary>
public sealed record SqlTranslationReport(
    string SourceDriver,
    IReadOnlyList<string> Targets,
    bool CheckOnly,
    IReadOnlyList<SqlFileAction> Actions,
    IReadOnlyList<SqlTranslationDiagnostic> Diagnostics,
    IReadOnlyList<string>? Warnings = null,
    IReadOnlyList<string>? Notes = null)
{
    /// <summary>Gets any non-fatal warnings produced during translation.</summary>
    public IReadOnlyList<string> Warnings { get; } = Warnings ?? [];

    /// <summary>Gets remarks about parts that a target left out on purpose.</summary>
    public IReadOnlyList<string> Notes { get; } = Notes ?? [];

    /// <summary>Gets a value indicating whether any translation or parse errors occurred.</summary>
    public bool HasErrors => Diagnostics.Count > 0;

    /// <summary>Gets a value indicating whether any generated file is missing, stale, or orphaned.</summary>
    public bool HasDrift => Actions.Any(static action =>
        action.Kind is SqlFileActionKind.Created or SqlFileActionKind.Updated or SqlFileActionKind.Deleted);

    /// <summary>Gets a value indicating whether the run succeeded.</summary>
    public bool Succeeded => !HasErrors && (!CheckOnly || !HasDrift);
}
