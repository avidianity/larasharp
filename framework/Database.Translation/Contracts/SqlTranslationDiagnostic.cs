namespace Larasharp.Framework.Database.Contracts;

/// <summary>Describes an unsupported construct or error found while translating a SQL file.</summary>
public sealed record SqlTranslationDiagnostic(
    string File,
    int Line,
    string Target,
    string Construct,
    string Reason,
    string Suggestion)
{
    /// <summary>Formats the diagnostic as a single actionable line.</summary>
    public string Format() =>
        $"{File}:{Line} [{Target}] {Construct}: {Reason} {Suggestion}";
}
