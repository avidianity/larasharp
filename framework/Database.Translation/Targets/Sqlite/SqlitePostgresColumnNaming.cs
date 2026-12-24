using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Derives the name that PostgreSQL gives to an output column without an alias.</summary>
internal static class SqlitePostgresColumnNaming
{
    private const string Unnamed = "?column?";

    /// <summary>Returns the column name, or <see langword="null"/> when it depends on a schema that the syntax tree does not show.</summary>
    internal static string? Infer(Node value) => Describe(value).Name;

    private static (string? Name, bool IsWeak) Describe(Node? value) =>
        value?.Unwrap() switch
        {
            ColumnRef column => Strong(column.Fields.LastOrDefault()?.String?.Sval),
            CollateClause collate => Describe(collate.Arg),
            FuncCall call => Strong(LastName(call.Funcname)),
            TypeCast cast => DescribeOrDefault(cast.Arg, LastName(cast.TypeName.Names)),
            CaseExpr choice => DescribeOrDefault(choice.Defresult, "case"),
            SubLink subquery => DescribeSubquery(subquery),
            SQLValueFunction function => Strong(DescribeValueFunction(function.Op)),
            var other => DescribeKeyword(other) is { } keyword ? Strong(keyword) : (Unnamed, true),
        };

    private static string? DescribeKeyword(object? value) =>
        value switch
        {
            CoalesceExpr => "coalesce",
            MinMaxExpr minMax => minMax.Op == MinMaxOp.IsGreatest ? "greatest" : "least",
            A_Expr { Kind: A_Expr_Kind.AexprNullif } => "nullif",
            RowExpr => "row",
            _ => null,
        };

    private static (string? Name, bool IsWeak) DescribeSubquery(SubLink subquery) =>
        subquery.SubLinkType switch
        {
            SubLinkType.ExistsSublink => Strong("exists"),
            SubLinkType.ExprSublink => Strong(DescribeFirstColumn(subquery.Subselect.SelectStmt)),
            _ => (Unnamed, true),
        };

    private static (string? Name, bool IsWeak) Strong(string? name) => (name, false);

    private static (string? Name, bool IsWeak) DescribeOrDefault(Node? value, string? fallback)
    {
        var inner = Describe(value);
        return inner.IsWeak ? (fallback, true) : inner;
    }

    private static string? DescribeFirstColumn(SelectStmt select)
    {
        while (select.Op != SetOperation.SetopNone)
            select = select.Larg;
        if (select.ValuesLists.Count > 0)
            return "column1";
        var target = select.TargetList.FirstOrDefault()?.ResTarget;
        return target is null || string.IsNullOrEmpty(target.Name) ? Infer(target?.Val ?? new Node()) : target.Name;
    }

    private static string? LastName(IList<Node> names) => names.LastOrDefault()?.String?.Sval;

    private static string? DescribeValueFunction(SQLValueFunctionOp op) =>
        op switch
        {
            SQLValueFunctionOp.SvfopCurrentTimestamp => "current_timestamp",
            SQLValueFunctionOp.SvfopCurrentDate => "current_date",
            SQLValueFunctionOp.SvfopCurrentTime => "current_time",
            _ => null,
        };
}
