namespace Larasharp.Framework.Validation.Rules;

/// <summary>Represents one date comparison constraint on a <see cref="DateConstraintRule"/>.</summary>
public sealed record DateConstraint(string Operator, string Target);
