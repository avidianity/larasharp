using PgSqlParser;
using System.Collections.Frozen;

namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>Recognises plain values: literals, casts of literals to known types, and arrays of them.</summary>
internal static class Constants
{
    private static readonly FrozenSet<string> TimeFunctions = BuiltInNames.List("now transaction_timestamp");

    private static readonly FrozenSet<string> ObjectTypes = BuiltInNames.List("regclass regconfig");

    private static readonly FrozenSet<SQLValueFunctionOp> TimeKeywords = new[]
    {
        SQLValueFunctionOp.SvfopCurrentDate, SQLValueFunctionOp.SvfopCurrentTime, SQLValueFunctionOp.SvfopCurrentTimeN,
        SQLValueFunctionOp.SvfopCurrentTimestamp, SQLValueFunctionOp.SvfopCurrentTimestampN, SQLValueFunctionOp.SvfopLocaltime,
        SQLValueFunctionOp.SvfopLocaltimeN, SQLValueFunctionOp.SvfopLocaltimestamp, SQLValueFunctionOp.SvfopLocaltimestampN,
    }.ToFrozenSet();

    internal static bool IsConstant(Node value, CreatedNames created) => value.Unwrap() switch
    {
        A_Const => true,
        TypeCast cast => ColumnTypes.IsKnown(cast.TypeName, created) && IsConstant(cast.Arg, created),
        A_ArrayExpr array => array.Elements.All(element => IsConstant(element, created)),
        _ => false,
    };

    /// <summary>Whether no cast function runs for the value. PostgreSQL reads a text literal directly as the type of the column.</summary>
    internal static bool IsLiteral(Node value) => value.Unwrap() switch
    {
        A_Const literal => literal.Isnull || literal.Sval is not null,
        TypeCast cast => cast.Arg.Unwrap() is A_Const { Sval: not null },
        _ => false,
    };

    /// <summary>Whether the cast only looks up a table, a sequence or a text search configuration by its written name. It runs no function for a cast, and locks nothing.</summary>
    internal static bool IsObjectName(TypeCast cast) =>
        cast.TypeName.ArrayBounds.Count == 0 && BuiltInNames.IsIn(cast.TypeName.Names, ObjectTypes) && cast.Arg.Unwrap() is A_Const { Sval: not null };

    /// <summary>Whether the value is the time at which the transaction started. PostgreSQL computes it once for all existing rows.</summary>
    internal static bool IsTransactionTime(Node value) => value.Unwrap() switch
    {
        SQLValueFunction keyword => TimeKeywords.Contains(keyword.Op),
        FuncCall { Args.Count: 0 } call => BuiltInNames.IsIn(call.Funcname, TimeFunctions),
        TypeCast cast => ColumnTypes.IsMoment(cast.TypeName) && IsTransactionTime(cast.Arg),
        _ => false,
    };

    internal static bool IsNull(Node value) => value.Unwrap() switch
    {
        A_Const literal => literal.Isnull,
        TypeCast cast => IsNull(cast.Arg),
        _ => false,
    };
}
