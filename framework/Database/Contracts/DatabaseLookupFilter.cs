namespace Larasharp.Framework.Database.Contracts;

/// <summary>One more condition of a <see cref="DatabaseLookup"/>.</summary>
/// <param name="Column">The column to compare.</param>
/// <param name="Value">The value to compare with. Null compares with <c>IS NULL</c> or <c>IS NOT NULL</c>.</param>
/// <param name="Negate">Whether the column must not have the value.</param>
public sealed record DatabaseLookupFilter(string Column, object? Value, bool Negate = false);
