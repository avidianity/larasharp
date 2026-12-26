using Google.Protobuf;
using Google.Protobuf.Collections;
using PgSqlParser;
using System.Collections.Frozen;

namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>
/// Recognises index expressions of one table that cannot fail for a row.
/// An operator may only compare one column with plain values, because two columns can need a conversion that fails.
/// </summary>
/// <param name="table">The table of the index.</param>
/// <param name="created">Knows the types of the columns.</param>
internal sealed class IndexExpressions(RangeVar table, CreatedNames created)
{
    private static readonly FrozenSet<string> TextFunctions = BuiltInNames.List("lower upper btrim ltrim rtrim");
    private static readonly FrozenSet<string> Functions = BuiltInNames.List("lower upper btrim ltrim rtrim length char_length octet_length");
    private static readonly FrozenSet<string> Operators = BuiltInNames.List("= <> < <= > >= BETWEEN @> <@ ?");
    private static readonly FrozenSet<string> JsonOperators = BuiltInNames.List("-> #>");
    private static readonly FrozenSet<string> JsonTextOperators = BuiltInNames.List("->> #>>");
    private static readonly FrozenSet<string> PlainText = BuiltInNames.List("text");
    private static readonly FrozenSet<string> Patterns = BuiltInNames.List("~~ !~~");

    /// <summary>The types of plain values. A comparison with a float is not here, because it converts a numeric column, and this can fail.</summary>
    private static readonly FrozenSet<string> Types = BuiltInNames.List(
        "text varchar bpchar bool int2 int4 int8 numeric date time timestamp timestamptz interval uuid inet jsonb");

    /// <summary>Whether every column of the index surely exists, and the index accepts all its values. An expression that is not safe is left to <see cref="AreSafe"/>.</summary>
    internal bool HaveKnownColumns(IndexStmt index) =>
        index.IndexParams.All(node => IsKey(node.IndexElem, index.AccessMethod)) &&
        index.IndexIncludingParams.All(node => created.FindColumn(table, node.IndexElem.Name) is not null) &&
        index.Descendants<ColumnRef>().All(column => TypeOf(column) is not null);

    internal bool AreSafe(IndexStmt index) =>
        index.IndexParams.All(node => created.IsKnownClass(node.IndexElem.Opclass) && (node.IndexElem.Expr is null || IsSafe(node.IndexElem.Expr))) &&
        (index.WhereClause is null || IsSafe(index.WhereClause)) &&
        !(created.HasOwnCasts && (index.Descendants<A_Expr>().Any() || index.Descendants<CoalesceExpr>().Any()));

    private bool IsKey(IndexElem key, string method) =>
        IsSafeCollation(key.Collation) &&
        (key.Expr is null
            ? IndexableTypes.CanIndex(created.FindColumn(table, key.Name), method)
            : !IsSafe(key.Expr) || IndexableTypes.CanIndex(TypeOf(key.Expr), method));

    private bool IsSafeCollation(RepeatedField<Node> name) => name.Count == 0 || created.FindCollation(name) is { IsDeterministic: true };

    /// <summary>Finds the type of a value that depends on a column, or null when it is not sure. Refuse a value without a type.</summary>
    private ColumnType? TypeOf(Node value) => value.Unwrap() switch
    {
        ColumnRef column => TypeOf(column),
        CollateClause collation => TypeOf(collation.Arg),
        CoalesceExpr choice => choice.Args.FirstOrDefault(part => !IsPlain(part)) is { } part ? TypeOf(part) : null,
        FuncCall call => TypeOf(call),
        A_Expr operation => TypeOf(operation),
        BoolExpr or NullTest or BooleanTest => ColumnType.BuiltIn("bool"),
        _ => null,
    };

    /// <summary>A function for text keeps the collation of its first argument.</summary>
    private ColumnType? TypeOf(FuncCall call) => call.Args.Count == 0 || TypeOf(call.Args[0]) is not { } type ? null
        : BuiltInNames.IsIn(call.Funcname, TextFunctions) ? ColumnType.BuiltIn("text") with { Collation = type.Collation }
        : BuiltInNames.IsIn(call.Funcname, Functions) ? ColumnType.BuiltIn("int4")
        : null;

    private ColumnType? TypeOf(A_Expr operation) =>
        operation.Kind == A_Expr_Kind.AexprNullif ? TypeOf(operation.Lexpr)
        : BuiltInNames.IsIn(operation.Name, JsonOperators) ? ColumnType.BuiltIn("jsonb")
        : BuiltInNames.IsIn(operation.Name, JsonTextOperators) ? ColumnType.BuiltIn("text")
        : BuiltInNames.IsIn(operation.Name, Operators) || BuiltInNames.IsIn(operation.Name, Patterns) ? ColumnType.BuiltIn("bool")
        : null;

    private bool IsComparable(Node value) => IsSafe(value) && TypeOf(value) is { } type && IndexableTypes.IsComparable(type);

    /// <summary>Whether the index looks into a value that is not surely <c>jsonb</c>.</summary>
    internal bool LookIntoOther(IndexStmt index) => index.Descendants<A_Expr>()
        .Any(operation => IsJsonOperation(operation) && !IsJson(operation.Lexpr));

    private bool IsSafe(Node part) => IsPlain(part) || part.Unwrap() switch
    {
        ColumnRef column => TypeOf(column) is not null,
        CollateClause collation => IsSafeCollation(collation.Collname) && IsSafe(collation.Arg),
        FuncCall call => IsSafeCall(call),
        CoalesceExpr choice => IsSafeChoice(part, choice),
        A_Expr operation => IsSafeOperation(operation),
        var test => IsSafeTest(test),
    };

    private bool IsSafeChoice(Node value, CoalesceExpr choice) =>
        choice.Args.Count(part => !IsPlain(part)) <= 1 && choice.Args.All(IsSafe) && !ConvertsDate(value, choice);

    /// <summary>Whether <c>coalesce</c> converts a column of dates because of another value. This fails for a date that is too late for a <c>timestamp</c>.</summary>
    private bool ConvertsDate(Node value, CoalesceExpr choice) =>
        TypeOf(value) is { Kind: TypeKind.BuiltIn, Name: "date" } && choice.Descendants<TypeCast>().Any(static cast => cast.TypeName.Names[^1].String.Sval != "date");

    private bool IsSafeTest(IMessage? part) => part switch
    {
        BoolExpr condition => condition.Args.All(IsSafe),
        NullTest test => IsSafe(test.Arg),
        BooleanTest test => IsSafe(test.Arg),
        _ => false,
    };

    /// <summary>Whether the call surely runs a listed function for text. For another type, PostgreSQL could choose another function.</summary>
    private bool IsSafeCall(FuncCall call) =>
        BuiltInNames.IsIn(call.Funcname, Functions) &&
        !created.HasOwnFunction(call.Funcname) &&
        call.Args.Count > 0 &&
        IsText(call.Args[0]) &&
        IsSafe(call.Args[0]) &&
        call.Args.Skip(1).All(IsPlain);

    private bool IsSafeOperation(A_Expr operation)
    {
        if (operation.Lexpr is null || created.HasOwnOperator(operation))
            return false;
        if (IsJsonOperation(operation))
            return IsJson(operation.Lexpr) && IsPlain(operation.Rexpr);
        if (BuiltInNames.IsIn(operation.Name, Patterns))
            return IsSafe(operation.Lexpr) && IndexableTypes.CanMatch(TypeOf(operation.Lexpr)) && ArePatterns(operation);
        return BuiltInNames.IsIn(operation.Name, Operators) && IsSafeComparison(operation);
    }

    private bool IsSafeComparison(A_Expr operation) =>
        (IsComparable(operation.Lexpr) && IsPlain(operation.Rexpr)) || (IsPlain(operation.Lexpr) && IsComparable(operation.Rexpr));

    private static bool IsJsonOperation(A_Expr operation) =>
        BuiltInNames.IsIn(operation.Name, JsonOperators) || BuiltInNames.IsIn(operation.Name, JsonTextOperators);

    private bool IsJson(Node? value) => value?.Unwrap() switch
    {
        ColumnRef column => TypeOf(column) is { IsJsonb: true },
        A_Expr operation => BuiltInNames.IsIn(operation.Name, JsonOperators) && IsJson(operation.Lexpr),
        _ => false,
    };

    private bool IsText(Node value) => value.Unwrap() switch
    {
        ColumnRef column => TypeOf(column) is { IsText: true },
        A_Const literal => literal.Sval is not null,
        CollateClause collation => IsText(collation.Arg),
        FuncCall call => BuiltInNames.IsIn(call.Funcname, TextFunctions),
        CoalesceExpr choice => choice.Args.All(IsText),
        A_Expr operation => BuiltInNames.IsIn(operation.Name, JsonTextOperators),
        _ => false,
    };

    /// <summary>Finds the type of a column of this table. Without such a column, PostgreSQL reads <c>table.name</c> as a call of the function <c>name</c>.</summary>
    private ColumnType? TypeOf(ColumnRef column) =>
        column.Fields[^1].String is { } name && IsThisTable([.. column.Fields.SkipLast(1).Select(static part => part.String?.Sval ?? "")])
            ? created.FindColumn(table, name.Sval)
            : null;

    private bool IsThisTable(string[] name) => name switch
    {
        [] => true,
        [var only] => only == table.Relname,
        [var schema, var only] => schema == table.Schemaname && only == table.Relname,
        _ => false,
    };

    private bool IsPlain(Node value) => value.Unwrap() switch
    {
        A_Const => true,
        TypeCast cast => (BuiltInNames.IsIn(cast.TypeName.Names, Types) || created.IsEnum(cast.TypeName)) && IsPlain(cast.Arg),
        A_ArrayExpr array => array.Elements.All(IsPlain),
        List list => list.Items.All(IsPlain),
        _ => false,
    };

    /// <summary>Whether the right side has only fixed patterns. A list must be written with <c>array</c>, because a text such as <c>'{a,b}'</c> hides its patterns.</summary>
    private static bool ArePatterns(A_Expr operation) => operation.Kind is A_Expr_Kind.AexprOpAny or A_Expr_Kind.AexprOpAll
        ? WithoutTextCast(operation.Rexpr, isArray: true).Unwrap() is A_ArrayExpr list && list.Elements.All(IsPattern)
        : IsPattern(operation.Rexpr);

    /// <summary>Whether the value is a fixed pattern. One that ends with a single escape character fails, but only for some rows.</summary>
    private static bool IsPattern(Node value) =>
        WithoutTextCast(value, isArray: false).Unwrap() is A_Const { Sval.Sval: { } text } && text.Reverse().TakeWhile(static letter => letter == '\\').Count() % 2 == 0;

    /// <summary>Removes a cast to <c>text</c>, which never changes a text. A cast to another type can shorten it, and move the escape character to its end.</summary>
    private static Node WithoutTextCast(Node value, bool isArray) =>
        value.Unwrap() is TypeCast cast && cast.TypeName.ArrayBounds.Count > 0 == isArray && BuiltInNames.IsIn(cast.TypeName.Names, PlainText) ? cast.Arg : value;
}
