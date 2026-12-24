using System.Globalization;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>
/// The value types for exact <c>numeric(p, s)</c>. A value has at most 15 digits, so the nearest double identifies it,
/// and <c>value * 10^s</c> rounds to the exact integer number of units.
/// </summary>
internal static class SqliteScaledNumeric
{
    internal const int MaxDigits = 15;

    internal static bool IsScaled(SqlValueType type) =>
        type is >= SqlValueType.NumericScale0 and <= SqlValueType.NumericScale15;

    internal static SqlValueType OfScale(int scale) => SqlValueType.NumericScale0 + scale;

    internal static int ScaleOf(SqlValueType type) => type - SqlValueType.NumericScale0;

    /// <summary>Renders a power of ten as a real, so that SQLite uses floating-point arithmetic with it.</summary>
    internal static string PowerOfTen(int exponent) => "1" + new string('0', exponent) + ".0";

    /// <summary>Reads a decimal constant that a double identifies: at most 15 digits, without an exponent.</summary>
    internal static bool TryParseConstant(string text, out decimal value)
    {
        const NumberStyles styles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;
        return decimal.TryParse(text, styles, CultureInfo.InvariantCulture, out value)
            && value.Scale <= MaxDigits
            && Math.Abs(value) < PowerOfTenDecimal(MaxDigits - value.Scale);
    }

    internal static decimal PowerOfTenDecimal(int exponent)
    {
        var power = 1m;
        for (var i = 0; i < exponent; i++)
            power *= 10m;
        return power;
    }

    internal static string RenderConstant(decimal value)
    {
        var text = value.ToString(CultureInfo.InvariantCulture);
        return value < 0 ? $"({text})" : text;
    }

    /// <summary>PostgreSQL rounds a value that does not fit the scale. This check refuses it, and a value outside the precision.</summary>
    internal static string BuildColumnCheck(string column, int precision, int scale)
    {
        var power = PowerOfTen(scale);
        var rounded = scale == 0 ? $"round({column})" : $"round({column} * {power}) / {power}";
        return $"({column} IS NULL OR (typeof({column}) IN ('integer', 'real') AND {rounded} = {column} AND abs({column}) < {PowerOfTen(precision - scale)}))";
    }

    /// <summary>A column keeps every value when neither the scale nor the number of integer digits becomes smaller.</summary>
    internal static bool CanWiden(SqlValueType source, int? sourcePrecision, SqlValueType target, int? targetPrecision) =>
        IsScaled(source)
        && IsScaled(target)
        && ScaleOf(target) >= ScaleOf(source)
        && targetPrecision - ScaleOf(target) >= sourcePrecision - ScaleOf(source);
}
