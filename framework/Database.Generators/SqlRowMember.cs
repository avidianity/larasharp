namespace Larasharp.Framework.Database.Generators;

internal sealed class SqlRowMember : IEquatable<SqlRowMember>
{
    public SqlRowMember(
        string name,
        string columnName,
        string typeName,
        bool isValueType,
        bool isNullable,
        bool isConstructorParameter,
        bool isUnconstrainedTypeParameter = false,
        bool isTypeParameter = false)
    {
        Name = name;
        ColumnName = columnName;
        TypeName = typeName;
        IsValueType = isValueType;
        IsNullable = isNullable;
        IsConstructorParameter = isConstructorParameter;
        IsUnconstrainedTypeParameter = isUnconstrainedTypeParameter;
        IsTypeParameter = isTypeParameter;
    }

    public string Name { get; }
    public string ColumnName { get; }
    public string TypeName { get; }
    public bool IsValueType { get; }
    public bool IsNullable { get; }
    public bool IsConstructorParameter { get; }
    public bool IsUnconstrainedTypeParameter { get; }
    public bool IsTypeParameter { get; }

    public bool Equals(SqlRowMember? other) =>
        other is not null
        && Name == other.Name
        && ColumnName == other.ColumnName
        && TypeName == other.TypeName
        && IsValueType == other.IsValueType
        && IsNullable == other.IsNullable
        && IsConstructorParameter == other.IsConstructorParameter
        && IsUnconstrainedTypeParameter == other.IsUnconstrainedTypeParameter
        && IsTypeParameter == other.IsTypeParameter;

    public override bool Equals(object? obj) => Equals(obj as SqlRowMember);

    public override int GetHashCode()
    {
        unchecked
        {
            var hash = StringComparer.Ordinal.GetHashCode(Name);
            hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(ColumnName);
            hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(TypeName);
            hash = (hash * 397) ^ (IsValueType ? 1 : 0);
            hash = (hash * 397) ^ (IsNullable ? 2 : 0);
            hash = (hash * 397) ^ (IsConstructorParameter ? 4 : 0);
            hash = (hash * 397) ^ (IsUnconstrainedTypeParameter ? 8 : 0);
            hash = (hash * 397) ^ (IsTypeParameter ? 16 : 0);
            return hash;
        }
    }
}
