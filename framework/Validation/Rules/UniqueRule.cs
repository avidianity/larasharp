namespace Larasharp.Framework.Validation.Rules;

/// <summary>Fluent builder for Laravel 13 <c>Rule.Unique(table, column)</c> raw SQL validation.</summary>
public sealed class UniqueRule(string table, string? column = null) : DatabaseRule<UniqueRule>("unique", table, column)
{
    /// <summary>Optional record identifier to ignore during uniqueness checks.</summary>
    public object? IgnoredId { get; private set; }

    /// <summary>Identifier column name paired with <see cref="IgnoredId"/>.</summary>
    public string IgnoredIdColumn { get; private set; } = "id";

    /// <summary>Ignores the row whose <paramref name="idColumn"/> matches <paramref name="id"/>.</summary>
    public UniqueRule Ignore(object id, string idColumn = "id")
    {
        ArgumentNullException.ThrowIfNull(id);
        IgnoredId = id;
        IgnoredIdColumn = ValidateColumnName(idColumn, nameof(idColumn));
        return this;
    }
}
