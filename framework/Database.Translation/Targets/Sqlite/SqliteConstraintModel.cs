using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Represents a check or foreign key of a column, or any constraint of a table, with its syntax tree.</summary>
internal sealed class SqliteConstraintModel(SqliteObjectName? name, Constraint ast)
{
    internal SqliteObjectName? Name { get; set; } = name;
    internal Constraint Ast { get; } = ast;

    internal SqliteObjectKind Kind => KindOf(Ast.Contype);

    internal static SqliteObjectKind KindOf(ConstrType type) =>
        type switch
        {
            ConstrType.ConstrForeign => SqliteObjectKind.ForeignKey,
            ConstrType.ConstrCheck => SqliteObjectKind.Check,
            _ => SqliteObjectKind.Key,
        };

    internal SqliteConstraintModel Clone() => new(Name, Ast.Clone());
}
