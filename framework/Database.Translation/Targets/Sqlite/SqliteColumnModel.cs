using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Represents a translated SQLite column definition in the schema catalog, keeping inline constraints as AST nodes.</summary>
internal sealed class SqliteColumnModel(string name, string typeName, SqlValueType valueType)
{
    internal string Name { get; set; } = name;
    internal string TypeName { get; set; } = typeName;
    internal SqlValueType ValueType { get; set; } = valueType;

    /// <summary>The length of a <c>varchar(n)</c>, or the precision of a <c>numeric(p, s)</c>.</summary>
    internal int? SizeLimit { get; set; }

    internal bool IsVarchar { get; set; }

    internal bool IsNotNull { get; set; }
    internal bool IsPrimaryKey { get; set; }
    internal SqliteObjectName? PrimaryKeyConstraintName { get; set; }
    internal bool IsAutoIncrement { get; set; }
    internal bool IsGeneratedAlwaysIdentity { get; set; }
    internal bool IsUnique { get; set; }
    internal SqliteObjectName? UniqueConstraintName { get; set; }
    internal string? NotNullConstraintName { get; set; }
    internal string? DefaultExpression { get; set; }
    internal string? Collation { get; set; }
    internal Node? GeneratedExprAst { get; set; }
    internal string? GeneratedKind { get; set; }
    internal SqlFragment? TypeCheckSql { get; set; }
    internal List<SqliteConstraintModel> InlineConstraints { get; } = [];

    internal IEnumerable<(SqliteObjectName Name, SqliteObjectKind Kind)> EnumerateNames()
    {
        if (PrimaryKeyConstraintName is not null)
            yield return (PrimaryKeyConstraintName, SqliteObjectKind.Key);
        if (UniqueConstraintName is not null)
            yield return (UniqueConstraintName, SqliteObjectKind.Key);
        foreach (var constraint in InlineConstraints)
        {
            if (constraint.Name is not null)
                yield return (constraint.Name, constraint.Kind);
        }
    }

    internal SqliteColumnModel Clone()
    {
        var copy = new SqliteColumnModel(Name, TypeName, ValueType)
        {
            SizeLimit = SizeLimit,
            IsVarchar = IsVarchar,
            IsNotNull = IsNotNull,
            IsPrimaryKey = IsPrimaryKey,
            PrimaryKeyConstraintName = PrimaryKeyConstraintName,
            IsAutoIncrement = IsAutoIncrement,
            IsGeneratedAlwaysIdentity = IsGeneratedAlwaysIdentity,
            IsUnique = IsUnique,
            UniqueConstraintName = UniqueConstraintName,
            NotNullConstraintName = NotNullConstraintName,
            DefaultExpression = DefaultExpression,
            Collation = Collation,
            GeneratedExprAst = GeneratedExprAst?.Clone(),
            GeneratedKind = GeneratedKind,
            TypeCheckSql = TypeCheckSql,
        };
        foreach (var c in InlineConstraints)
            copy.InlineConstraints.Add(c.Clone());
        return copy;
    }

    internal string Render(SqliteTableModel? table, SqliteTranslationContext context)
    {
        var effectiveType = IsPrimaryKey && !IsAutoIncrement && string.Equals(TypeName, "INTEGER", StringComparison.Ordinal)
            ? "INT"
            : TypeName;
        var parts = new List<SqlFragment> { SqliteIdentifierHelper.QuoteIdentifier(Name), effectiveType };
        AppendKeyAndNullability(parts);
        AppendOptionalClauses(parts, context);
        foreach (var inline in InlineConstraints)
            parts.Add(SqliteConstraintTranslator.RenderInlineConstraint(inline, table, context));
        return SqlFragment.Join(" ", parts).Text;
    }

    /// <summary>PostgreSQL rounds the value of a generated column to the scale of the column.</summary>
    private SqlFragment TranslateGeneratedValue(Node expression, SqliteTranslationContext context)
    {
        var value = SqliteExpressionTranslator.Translate(expression, context);
        return SqliteScaledNumeric.IsScaled(ValueType) || SqliteScaledNumeric.IsScaled(value.Type)
            ? SqliteConversionTable.Convert(value, ValueType, ConversionContext.Assignment, $"generated column '{Name}'", context, SizeLimit).Sql
            : value.Sql;
    }

    private void AppendKeyAndNullability(List<SqlFragment> parts)
    {
        if (IsPrimaryKey)
            parts.Add(IsAutoIncrement ? "PRIMARY KEY AUTOINCREMENT NOT NULL" : "PRIMARY KEY NOT NULL");
        else if (IsNotNull)
            parts.Add("NOT NULL");
        if (IsUnique)
            parts.Add("UNIQUE");
    }

    private void AppendOptionalClauses(List<SqlFragment> parts, SqliteTranslationContext context)
    {
        if (DefaultExpression is not null)
            parts.Add($"DEFAULT {DefaultExpression}");
        if (Collation is not null)
            parts.Add($"COLLATE {Collation}");
        if (GeneratedExprAst is not null && GeneratedKind is not null)
        {
            var value = TranslateGeneratedValue(GeneratedExprAst, context);
            context.RejectIf(string.Equals(GeneratedKind, "VIRTUAL", StringComparison.Ordinal) && value.IsGuarded, $"virtual generated column '{Name}'",
                "The expression can raise an error, for example for a division by zero. PostgreSQL raises it when a query reads the column, and SQLite already when a row is written.",
                "Use STORED, or prevent the error in the expression, for example with nullif(x, 0) for a divisor.");
            parts.Add($"GENERATED ALWAYS AS ({value}) {GeneratedKind}");
        }
        if (TypeCheckSql is not null)
            parts.Add($"CHECK ({TypeCheckSql})");
    }
}
