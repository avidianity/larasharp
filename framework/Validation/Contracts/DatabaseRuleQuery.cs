namespace Larasharp.Framework.Validation.Contracts;

/// <summary>Immutable lookup descriptor for <c>exists</c> and <c>unique</c> database validation rules.</summary>
public sealed record DatabaseRuleQuery(
    string Table,
    string Column,
    object? Value,
    object? IgnoreValue = null,
    string? IgnoreColumn = null,
    IReadOnlyList<DatabaseRuleClause>? Clauses = null,
    string? ConnectionName = null);
