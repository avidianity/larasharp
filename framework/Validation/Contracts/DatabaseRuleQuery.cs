namespace Larasharp.Framework.Validation.Contracts;

/// <summary>Immutable lookup descriptor for <c>exists</c> and <c>unique</c> database validation rules.</summary>
public sealed record DatabaseRuleQuery(
    string Table,
    string Column,
    object? Value,
    object? IgnoreValue = null,
    string? IgnoreColumn = null,
    IReadOnlyList<DatabaseRuleClause>? Clauses = null,
    string? ConnectionName = null)
{
    /// <summary>When <see langword="true"/>, marks a <c>unique</c> lookup where ambiguous offset-free timestamps fail closed across wall-clock and UTC readings.</summary>
    public bool IsUnique { get; init; }
}
