using PgSqlParser;
using System.Globalization;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>A number that PostgreSQL computes while it plans a query. A <see langword="null"/> value stands for a constant NULL.</summary>
internal sealed record SqliteConstantNumber(SqlValueType Type, decimal? Value)
{
    /// <summary>Computes a constant expression, or returns <see langword="null"/> when the node is not one that this class knows.</summary>
    internal static SqliteConstantNumber? TryRead(Node? node)
    {
        try
        {
            return node?.Unwrap() switch
            {
                A_Const constant => ReadLiteral(constant),
                TypeCast cast => Cast(TryRead(cast.Arg), cast.TypeName),
                A_Expr { Kind: A_Expr_Kind.AexprOp, Name.Count: 1 } expr => Compute(expr),
                A_Expr { Kind: A_Expr_Kind.AexprNullif } expr => NullIf(TryRead(expr.Lexpr), TryRead(expr.Rexpr)),
                _ => null,
            };
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    private static SqliteConstantNumber? ReadLiteral(A_Const constant)
    {
        if (constant.Isnull)
            return new(SqlValueType.Null, null);
        var (text, type) = constant.ValCase switch
        {
            A_Const.ValOneofCase.Ival => (constant.Ival.Ival.ToString(CultureInfo.InvariantCulture), SqlValueType.Integer),
            A_Const.ValOneofCase.Fval => (constant.Fval.Fval, long.TryParse(constant.Fval.Fval, CultureInfo.InvariantCulture, out _) ? SqlValueType.BigInt : SqlValueType.Numeric),
            A_Const.ValOneofCase.Sval => (constant.Sval.Sval, SqlValueType.Text),
            _ => (string.Empty, SqlValueType.Unknown),
        };
        return decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? new(type, value) : null;
    }

    private static SqliteConstantNumber? Cast(SqliteConstantNumber? operand, TypeName type)
    {
        if (operand is null || ReadTarget(type) is not { } target)
            return null;
        if (operand.Value is not { } value || ReadScale(target, type) is not { } scale)
            return operand with { Type = target };
        var mode = operand.Type == SqlValueType.Double ? MidpointRounding.ToEven : MidpointRounding.AwayFromZero;
        return new(target, decimal.Round(value, Math.Clamp(scale, 0, 28), mode));
    }

    private static SqlValueType? ReadTarget(TypeName type) =>
        type.Names.LastOrDefault()?.String?.Sval switch
        {
            "int2" => SqlValueType.SmallInt,
            "int4" => SqlValueType.Integer,
            "int8" => SqlValueType.BigInt,
            "numeric" => SqlValueType.Numeric,
            "float4" or "float8" => SqlValueType.Double,
            _ => null,
        };

    /// <summary>Returns the number of decimals that a cast keeps, or <see langword="null"/> when it keeps all.</summary>
    private static int? ReadScale(SqlValueType target, TypeName type)
    {
        if (SqliteTypeRules.IsInteger(target))
            return 0;
        if (target != SqlValueType.Numeric || type.Typmods.Count == 0)
            return null;
        return type.Typmods.Count == 1 ? 0 : type.Typmods[1].AConst?.Ival?.Ival;
    }

    private static SqliteConstantNumber? Compute(A_Expr expr)
    {
        var left = expr.Lexpr is null ? new SqliteConstantNumber(SqlValueType.Integer, 0) : TryRead(expr.Lexpr);
        var right = TryRead(expr.Rexpr);
        if (left is null || right is null)
            return null;
        var type = Unify(left.Type, right.Type);
        return left.Value is { } a && right.Value is { } b ? Compute(expr.Name[0].String?.Sval, type, a, b) : new(type, null);
    }

    private static SqlValueType Unify(SqlValueType left, SqlValueType right)
    {
        if (left == SqlValueType.Double || right == SqlValueType.Double)
            return SqlValueType.Double;
        return SqliteTypeRules.IsInteger(left) && SqliteTypeRules.IsInteger(right) ? SqlValueType.BigInt : SqlValueType.Numeric;
    }

    private static SqliteConstantNumber? Compute(string? op, SqlValueType type, decimal a, decimal b) =>
        op switch
        {
            "+" => new(type, a + b),
            "-" => new(type, a - b),
            "*" => new(type, a * b),
            "/" when b != 0 => new(type, type == SqlValueType.BigInt ? decimal.Truncate(a / b) : a / b),
            "%" when b != 0 => new(type, a % b),
            _ => null,
        };

    private static SqliteConstantNumber? NullIf(SqliteConstantNumber? value, SqliteConstantNumber? excluded) =>
        value is null || excluded is null ? null : value with { Value = value.Value == excluded.Value ? null : value.Value };
}
