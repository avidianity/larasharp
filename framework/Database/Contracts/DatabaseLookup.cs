namespace Larasharp.Framework.Database.Contracts;

/// <summary>Asks whether a table has a row with a value, for the validation rules <c>exists</c> and <c>unique</c>.</summary>
/// <param name="Table">The table, with or without its schema.</param>
/// <param name="Column">The column that must have the value.</param>
/// <param name="Value">The value, which can be the text that a client sent.</param>
/// <param name="Filters">The other conditions for the row.</param>
public sealed record DatabaseLookup(string Table, string Column, object? Value, IReadOnlyList<DatabaseLookupFilter> Filters)
{
    /// <summary>
    /// Gets a value indicating whether a row makes the value invalid. A driver that cannot tell two readings of a value apart, such as a time
    /// without a zone, then has to match both.
    /// </summary>
    public bool IsUnique { get; init; }
}
