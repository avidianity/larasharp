namespace Larasharp.Framework.Validation.Contracts;

/// <summary>Immutable SQL filter clause attached to a <see cref="DatabaseRuleQuery"/>.</summary>
public sealed record DatabaseRuleClause(
    DatabaseRuleClauseKind Kind,
    string Column,
    object? Value = null);
