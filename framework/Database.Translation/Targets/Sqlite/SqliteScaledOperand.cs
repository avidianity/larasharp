namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>
/// An exact number as an integer count of units of <c>10^-Scale</c>, with the condition that finds a value of more than 15 digits.
/// The condition stays separate, so that an outer operation evaluates it once instead of nesting it.
/// </summary>
internal readonly record struct SqliteScaledOperand(SqlFragment Units, int Scale, SqlFragment? RangeCheck = null)
{
    internal static bool TryCreate(TranslatedExpr expr, out SqliteScaledOperand operand)
    {
        operand = default;
        if (expr.IsParameter)
            return false;
        if (SqliteScaledNumeric.IsScaled(expr.Type))
        {
            var scale = SqliteScaledNumeric.ScaleOf(expr.Type);
            operand = expr.UnitsSql is { } units
                ? new SqliteScaledOperand(units, scale, expr.RangeCheckSql)
                : new SqliteScaledOperand(scale == 0 ? expr.Sql : $"round({expr.Sql} * {SqliteScaledNumeric.PowerOfTen(scale)})", scale);
            return true;
        }
        if (SqliteTypeRules.IsInteger(expr.Type) || expr.Type == SqlValueType.IntegralNumeric)
        {
            operand = new SqliteScaledOperand(expr.Sql, 0);
            return true;
        }
        if (expr.Type != SqlValueType.DecimalLiteral || !TryReadConstant(expr, out var value))
            return false;
        operand = new SqliteScaledOperand(
            SqliteScaledNumeric.RenderConstant(decimal.Truncate(value * SqliteScaledNumeric.PowerOfTenDecimal(value.Scale))), value.Scale);
        return true;
    }

    /// <summary>Reads the value of an integer or decimal literal, with or without a sign.</summary>
    internal static bool TryReadConstant(TranslatedExpr expr, out decimal value)
    {
        value = 0m;
        if (expr.IntLiteral is { } integer && SqliteTypeRules.IsInteger(expr.Type))
        {
            value = integer;
            return Math.Abs(value) < SqliteScaledNumeric.PowerOfTenDecimal(SqliteScaledNumeric.MaxDigits);
        }
        return expr.Type == SqlValueType.DecimalLiteral && SqliteScaledNumeric.TryParseConstant(expr.Sql.Text.Trim('(', ')'), out value);
    }

    /// <summary>The units at a larger scale.</summary>
    internal SqlFragment UnitsAt(int scale) =>
        scale == Scale ? Units : $"({Units} * {SqliteScaledNumeric.PowerOfTen(scale - Scale)})";

    /// <summary>The units as one value that raises an error when it is out of range, for use inside an aggregate function.</summary>
    internal SqlFragment GuardedUnits =>
        RangeCheck is null ? Units : SqliteRuntimeGuard.NumericInRange(RangeCheck, Units, Units);

    /// <summary>Adds a limit on the units: a value of <c>10^digits</c> units or more raises an error.</summary>
    internal SqliteScaledOperand LimitDigits(int digits) =>
        this with { RangeCheck = Join(RangeCheck, $"abs({Units}) >= {SqliteScaledNumeric.PowerOfTen(digits)}") };

    /// <summary>Rounds half away from zero, as PostgreSQL rounds numeric. Dividing whole units keeps a half exact.</summary>
    internal SqliteScaledOperand RoundTo(int scale) =>
        scale >= Scale ? this : new SqliteScaledOperand($"round({Units} / {SqliteScaledNumeric.PowerOfTen(Scale - scale)})", scale, RangeCheck);

    internal TranslatedExpr ToExpr()
    {
        var value = Scale == 0 ? Units : $"({Units} / {SqliteScaledNumeric.PowerOfTen(Scale)})";
        var sql = RangeCheck is null ? value : SqliteRuntimeGuard.NumericInRange(RangeCheck, value, value);
        return new TranslatedExpr(sql, SqliteScaledNumeric.OfScale(Scale), UnitsSql: Units, RangeCheckSql: RangeCheck);
    }

    internal static SqlFragment? Join(params ReadOnlySpan<SqlFragment?> checks)
    {
        SqlFragment? joined = null;
        foreach (var check in checks)
        {
            if (check is not null)
                joined = joined is null ? check : $"{joined} OR {check}";
        }
        return joined;
    }
}
