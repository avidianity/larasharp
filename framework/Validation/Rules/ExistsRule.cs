namespace Larasharp.Framework.Validation.Rules;

/// <summary>Fluent builder for Laravel 13 <c>Rule.Exists(table, column)</c> raw SQL validation.</summary>
public sealed class ExistsRule(string table, string? column = null) : DatabaseRule<ExistsRule>("exists", table, column)
{
    /// <inheritdoc />
    public override string ToString() => Column is null ? $"exists:{Table}" : $"exists:{Table},{Column}";
}
