namespace Larasharp.Framework.Database.Contracts;

/// <summary>Overrides the database column name mapped to a <see cref="SqlRowAttribute"/> property or parameter.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, Inherited = false, AllowMultiple = false)]
public sealed class SqlColumnAttribute(string name) : Attribute
{
    public string Name { get; } = string.IsNullOrWhiteSpace(name)
        ? throw new ArgumentException("Column name cannot be empty.", nameof(name))
        : name;
}
