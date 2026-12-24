namespace Larasharp.Framework.Database.Contracts;

/// <summary>Records the planned or applied outcome for a single target SQL file.</summary>
public sealed record SqlFileAction(
    string Target,
    string RelativePath,
    SqlFileActionKind Kind,
    string? SourceRelativePath = null);
