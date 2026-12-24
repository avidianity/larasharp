namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Represents a translated SQLite column definition in the schema catalog.</summary>
internal sealed class SqliteColumnModel(string name, string typeName, SqlValueType valueType)
{
    internal string Name { get; set; } = name;
    internal string TypeName { get; set; } = typeName;
    internal SqlValueType ValueType { get; set; } = valueType;
    internal int? MaxLength { get; set; }
    internal bool IsNotNull { get; set; }
    internal bool IsPrimaryKey { get; set; }
    internal bool IsAutoIncrement { get; set; }
    internal bool IsGeneratedAlwaysIdentity { get; set; }
    internal bool IsUnique { get; set; }
    internal string? DefaultExpression { get; set; }
    internal string? Collation { get; set; }
    internal string? GeneratedClause { get; set; }
    internal string? TypeCheckSql { get; set; }
    internal List<string> ExtraConstraints { get; } = [];

    internal SqliteColumnModel Clone()
    {
        var copy = new SqliteColumnModel(Name, TypeName, ValueType)
        {
            MaxLength = MaxLength,
            IsNotNull = IsNotNull,
            IsPrimaryKey = IsPrimaryKey,
            IsAutoIncrement = IsAutoIncrement,
            IsGeneratedAlwaysIdentity = IsGeneratedAlwaysIdentity,
            IsUnique = IsUnique,
            DefaultExpression = DefaultExpression,
            Collation = Collation,
            GeneratedClause = GeneratedClause,
            TypeCheckSql = TypeCheckSql,
        };
        copy.ExtraConstraints.AddRange(ExtraConstraints);
        return copy;
    }

    internal string Render()
    {
        var effectiveType = IsPrimaryKey && !IsAutoIncrement && string.Equals(TypeName, "INTEGER", StringComparison.Ordinal)
            ? "INT"
            : TypeName;
        var parts = new List<string> { SqliteIdentifierHelper.QuoteIdentifier(Name), effectiveType };
        AppendKeyAndNullability(parts);
        AppendOptionalClauses(parts);
        parts.AddRange(ExtraConstraints);
        return string.Join(' ', parts);
    }

    private void AppendKeyAndNullability(List<string> parts)
    {
        if (IsPrimaryKey)
            parts.Add(IsAutoIncrement ? "PRIMARY KEY AUTOINCREMENT NOT NULL" : "PRIMARY KEY NOT NULL");
        else if (IsNotNull)
            parts.Add("NOT NULL");
        if (IsUnique)
            parts.Add("UNIQUE");
    }

    private void AppendOptionalClauses(List<string> parts)
    {
        if (DefaultExpression is not null)
            parts.Add($"DEFAULT {DefaultExpression}");
        if (Collation is not null)
            parts.Add($"COLLATE {Collation}");
        if (GeneratedClause is not null)
            parts.Add(GeneratedClause);
        if (TypeCheckSql is not null)
            parts.Add($"CHECK ({TypeCheckSql})");
    }
}
