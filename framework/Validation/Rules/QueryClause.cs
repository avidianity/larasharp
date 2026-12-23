namespace Larasharp.Framework.Validation.Rules;

/// <summary>Represents one parameterized SQL WHERE clause on a <see cref="DatabaseRule{TSelf}"/>.</summary>
public sealed record QueryClause(string Operator, string Column, object? Value);
