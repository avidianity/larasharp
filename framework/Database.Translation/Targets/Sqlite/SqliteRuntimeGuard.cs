using System.Globalization;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Builds SQLite expressions that raise a runtime error where PostgreSQL would give a value or an error that SQLite cannot match.</summary>
internal static class SqliteRuntimeGuard
{
    private const string DatePattern = "[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9]";

    private static readonly int[] UuidGroupLengths = [8, 4, 4, 4, 12];

    internal static string UuidPattern { get; } =
        string.Join('-', UuidGroupLengths.Select(static count => string.Concat(Enumerable.Repeat("[0-9a-f]", count))));

    /// <summary>Raises an SQLite error when the branch that contains it is evaluated: <c>bad JSON path: 'message: value'</c>.</summary>
    internal static string Raise(string message, string valueSql) =>
        $"json_extract('{{}}', {SqliteIdentifierHelper.QuoteStringLiteral(message + ": ")} || {valueSql})";

    /// <summary>SQLite turns 64-bit integer overflow into an approximate real, while PostgreSQL numeric stays exact.</summary>
    internal static string ExactInteger(string sql) =>
        $"(CASE WHEN typeof({sql}) = 'real' THEN {Raise("numeric value exceeds 64-bit integer range", sql)} ELSE {sql} END)";

    /// <summary>PostgreSQL raises an error for a cast to a narrower integer type that cannot hold the value. SQLite keeps the value.</summary>
    internal static string NarrowInteger(string sql, SqlValueType type)
    {
        var (name, min, max) = type == SqlValueType.SmallInt
            ? ("smallint", -32768L, 32767L)
            : ("integer", -2147483648L, 2147483647L);
        if (long.TryParse(sql.Trim('(', ')'), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var constant) && constant >= min && constant <= max)
            return sql;
        return string.Create(CultureInfo.InvariantCulture,
            $"(CASE WHEN {sql} NOT BETWEEN {min} AND {max} THEN {Raise(name + " out of range", sql)} ELSE {sql} END)");
    }

    /// <summary>Raises an error for a double that rounds to a value outside the integer type. PostgreSQL rounds half to even.</summary>
    internal static string DoubleInIntegerRange(string sql, SqlValueType type, string convertedSql)
    {
        var (name, tooLow, tooHigh) = type switch
        {
            SqlValueType.SmallInt => ("smallint", "< -32768.5", ">= 32767.5"),
            SqlValueType.Integer => ("integer", "< -2147483648.5", ">= 2147483647.5"),
            _ => ("bigint", "< -9223372036854775808.0", ">= 9223372036854775808.0"),
        };
        return $"(CASE WHEN {sql} {tooLow} OR {sql} {tooHigh} THEN {Raise(name + " out of range", sql)} ELSE {convertedSql} END)";
    }

    /// <summary>Rounds an average of integers half away from zero, as PostgreSQL casts numeric to integer.</summary>
    internal static string RoundAverage(string sql) => IntegerInDoubleRange(sql, $"round({sql})");

    /// <summary>Converts an integral real computed from an average of integers to a 64-bit integer.</summary>
    internal static string IntegerInDoubleRange(string sql, string integralSql) =>
        $"(CASE WHEN abs({sql}) > 2147483648 THEN {Raise("average is too large to round exactly", sql)} ELSE CAST({integralSql} AS INTEGER) END)";

    /// <summary>SQLite dates cover the years 1 to 9999. PostgreSQL continues past them, so the value raises an error.</summary>
    internal static string InDateRange(string sql, string sourceSql) =>
        $"(CASE WHEN {sourceSql} IS NULL THEN NULL WHEN {sql} >= '0001' THEN {sql} ELSE {Raise("date is outside the years 1 to 9999", sourceSql)} END)";

    internal static string IntegerParameter(string parameter, SqlValueType type)
    {
        var (name, range) = type switch
        {
            SqlValueType.SmallInt => ("smallint", $" AND {parameter} BETWEEN -32768 AND 32767"),
            SqlValueType.Integer => ("integer", $" AND {parameter} BETWEEN -2147483648 AND 2147483647"),
            _ => ("bigint", string.Empty),
        };
        return Require($"typeof({parameter}) = 'integer'{range}", parameter, parameter, name);
    }

    internal static string BooleanParameter(string parameter) =>
        Require($"{parameter} IN (0, 1)", parameter, parameter, "boolean");

    internal static string DoubleParameter(string parameter) =>
        Require($"typeof({parameter}) IN ('integer', 'real') OR {LooksNumeric(parameter)}", $"CAST({parameter} AS REAL)", parameter, "double precision");

    internal static string UuidParameter(string parameter) =>
        Require($"lower({parameter}) GLOB '{UuidPattern}'", $"lower({parameter})", parameter, "uuid");

    internal static string DateParameter(string parameter) =>
        Require($"{parameter} GLOB '{DatePattern}*' AND date({parameter}) IS NOT NULL", $"date({parameter})", parameter, "date");

    internal static string TemporalParameter(string parameter, SqlValueType type)
    {
        const string fullTime = "[0-9][0-9]:[0-9][0-9]:[0-9][0-9].[0-9][0-9][0-9][0-9][0-9][0-9][0-9]";
        var suffix = type == SqlValueType.Timestamptz ? "Z" : string.Empty;
        return $"(CASE WHEN {parameter} IS NULL THEN NULL "
            + $"WHEN {parameter} GLOB '{DatePattern}' THEN {parameter} || 'T00:00:00.0000000{suffix}' "
            + $"WHEN rtrim({parameter}, 'Z') GLOB '{DatePattern}T{fullTime}' THEN rtrim({parameter}, 'Z') || '{suffix}' "
            + $"ELSE {Raise($"parameter is not of type {(type == SqlValueType.Timestamptz ? "timestamptz" : "timestamp")}", parameter)} END)";
    }

    /// <summary>Raises an error when the condition is true: PostgreSQL would fail, or its exact result has too many digits for a double.</summary>
    internal static string NumericInRange(string failure, string valueSql, string reportedSql) =>
        $"(CASE WHEN {failure} THEN {Raise("numeric value has too many digits or divides by zero", reportedSql)} ELSE {valueSql} END)";

    /// <summary>Accepts a parameter that a <c>numeric(p, s)</c> holds without rounding.</summary>
    internal static string ScaledParameter(string parameter, int precision, int scale, bool acceptsReal)
    {
        var power = SqliteScaledNumeric.PowerOfTen(scale);
        var real = $"CAST({parameter} AS REAL)";
        var types = acceptsReal ? "'integer', 'real'" : "'integer'";
        return Require(
            $"(typeof({parameter}) IN ({types}) OR {IsExactDecimalText(parameter)}) "
                + $"AND round({real} * {power}) / {power} = {real} AND abs({real}) < {SqliteScaledNumeric.PowerOfTen(precision - scale)}",
            real, parameter, $"numeric({precision}, {scale})");
    }

    /// <summary>Accepts a parameter that keeps its value as a double, so that a comparison is exact.</summary>
    internal static string ComparedDecimalParameter(string parameter) =>
        $"(CASE WHEN {parameter} IS NULL OR typeof({parameter}) IN ('integer', 'real') THEN {parameter} WHEN {IsExactDecimalText(parameter)} "
        + $"THEN CAST({parameter} AS REAL) ELSE {Raise("parameter is not a number of at most 15 digits", parameter)} END)";

    private static string IsExactDecimalText(string parameter) =>
        $"(typeof({parameter}) = 'text' AND {LooksNumeric(parameter)} AND length(trim(replace(replace({parameter}, '-', ''), '.', ''), '0')) <= 15)";

    private static string LooksNumeric(string parameter) =>
        $"({parameter} GLOB '*[0-9]*' AND {parameter} NOT GLOB '*[^0-9.-]*')";

    private static string Require(string condition, string valueSql, string parameter, string typeName) =>
        $"(CASE WHEN {parameter} IS NULL THEN NULL WHEN {condition} THEN {valueSql} ELSE {Raise($"parameter is not of type {typeName}", parameter)} END)";
}
