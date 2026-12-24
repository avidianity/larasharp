namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Builds SQLite expressions that raise a runtime error where PostgreSQL would give a value or an error that SQLite cannot match.</summary>
internal static class SqliteRuntimeGuard
{
    private const string DatePattern = "[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9]";

    private static readonly int[] UuidGroupLengths = [8, 4, 4, 4, 12];

    internal static string UuidPattern { get; } =
        string.Join('-', UuidGroupLengths.Select(static count => string.Concat(Enumerable.Repeat("[0-9a-f]", count))));

    /// <summary>
    /// Raises an SQLite error when the branch that contains it is evaluated: <c>bad JSON path: 'message: value'</c>.
    /// The value must not make the message NULL, because <c>json_extract</c> returns NULL for a NULL path and raises nothing.
    /// </summary>
    internal static SqlFragment Raise(string message, SqlFragment value) =>
        RaiseText($"{SqliteIdentifierHelper.QuoteStringLiteral(message + ": ")} || coalesce({value}, 'NULL')", value);

    /// <summary>Raises an error that PostgreSQL raises for the same value.</summary>
    private static SqlFragment Fail(string message, SqlFragment value) => MarkFailure(Raise(message, value));

    /// <summary>Raises an error with the given text, which depends on a row when one of the checked values does.</summary>
    private static SqlFragment RaiseText(SqlFragment text, params ReadOnlySpan<SqlFragment> values)
    {
        var dependsOnRow = false;
        foreach (var value in values)
            dependsOnRow |= value.Has(SqlFacts.DependsOnRow);
        return SqlFragment.Of($"json_extract('{{}}', {text})").AsRaise().WithFacts(dependsOnRow ? SqlFacts.RowCheck : SqlFacts.ParameterCheck);
    }

    private static SqlFragment MarkFailure(SqlFragment check) => check.IsRowGuarded ? check.WithFacts(SqlFacts.Failure) : check;

    /// <summary>
    /// Returns the divisor, which raises an error when it is zero: SQLite would return NULL. PostgreSQL returns NULL for <c>NULL / 0</c>.
    /// </summary>
    internal static SqlFragment Divisor(TranslatedExpr dividend, TranslatedExpr divisor) =>
        $"coalesce(nullif({divisor.Sql}, 0), CASE WHEN {BothNotNull(dividend, divisor)} THEN {MarkFailure(RaiseText("'division by zero'", dividend.Sql, divisor.Sql))} END)";

    /// <summary>
    /// Returns the condition that a quotient or another operation on two numbers is not NULL. It names only the operands, so that a chain of
    /// divisions does not repeat itself in each check.
    /// </summary>
    internal static SqlFragment BothNotNull(TranslatedExpr left, TranslatedExpr right) =>
        $"({left.NotNullSql ?? IsNotNull(left.Sql)} AND {right.NotNullSql ?? IsNotNull(right.Sql)})";

    private static SqlFragment IsNotNull(SqlFragment sql) => $"{sql} IS NOT NULL";

    /// <summary>Whether PostgreSQL raises an error for a quotient because the divisor is zero.</summary>
    internal static SqlFragment IsDivisionByZero(SqlFragment dividendSql, SqlFragment divisorSql)
    {
        SqlFragment sql = $"({divisorSql} = 0 AND {dividendSql} IS NOT NULL)";
        return sql.Has(SqlFacts.DependsOnRow) ? sql.WithFacts(SqlFacts.Failure) : sql;
    }

    /// <summary>SQLite turns 64-bit integer overflow into an approximate real, while PostgreSQL numeric stays exact.</summary>
    internal static SqlFragment ExactInteger(SqlFragment sql) =>
        $"(CASE WHEN typeof({sql}) = 'real' THEN {Raise("numeric value exceeds 64-bit integer range", sql)} ELSE {sql} END)";

    /// <summary>PostgreSQL raises an error for a cast to a narrower integer type that cannot hold the value. SQLite keeps the value.</summary>
    internal static SqlFragment NarrowInteger(SqlFragment sql, SqlValueType type, long? constant)
    {
        var (name, min, max) = type == SqlValueType.SmallInt
            ? ("smallint", -32768L, 32767L)
            : ("integer", -2147483648L, 2147483647L);
        if (constant >= min && constant <= max)
            return sql;
        return $"(CASE WHEN {sql} NOT BETWEEN {min} AND {max} THEN {Fail(name + " out of range", sql)} ELSE {sql} END)";
    }

    /// <summary>Raises an error for a double that rounds to a value outside the integer type. PostgreSQL rounds half to even.</summary>
    internal static SqlFragment DoubleInIntegerRange(SqlFragment sql, SqlValueType type, SqlFragment convertedSql)
    {
        var (name, tooLow, tooHigh) = type switch
        {
            SqlValueType.SmallInt => ("smallint", "< -32768.5", ">= 32767.5"),
            SqlValueType.Integer => ("integer", "< -2147483648.5", ">= 2147483647.5"),
            _ => ("bigint", "< -9223372036854775808.0", ">= 9223372036854775808.0"),
        };
        return $"(CASE WHEN {sql} {tooLow} OR {sql} {tooHigh} THEN {Fail(name + " out of range", sql)} ELSE {convertedSql} END)";
    }

    /// <summary>Rounds an average of integers half away from zero, as PostgreSQL casts numeric to integer.</summary>
    internal static SqlFragment RoundAverage(SqlFragment sql) => IntegerInDoubleRange(sql, $"round({sql})");

    /// <summary>Converts an integral real computed from an average of integers to a 64-bit integer.</summary>
    internal static SqlFragment IntegerInDoubleRange(SqlFragment sql, SqlFragment integralSql) =>
        $"(CASE WHEN abs({sql}) > 2147483648 THEN {Raise("average is too large to round exactly", sql)} ELSE CAST({integralSql} AS INTEGER) END)";

    /// <summary>SQLite dates cover the years 1 to 9999. PostgreSQL continues past them, so the value raises an error.</summary>
    internal static SqlFragment InDateRange(SqlFragment sql, SqlFragment sourceSql) =>
        $"(CASE WHEN {sourceSql} IS NULL THEN NULL WHEN {sql} >= '0001' THEN {sql} ELSE {Raise("date is outside the years 1 to 9999", sourceSql)} END)";

    internal static SqlFragment IntegerParameter(SqlFragment parameter, SqlValueType type)
    {
        (string Name, SqlFragment Range) integer = type switch
        {
            SqlValueType.SmallInt => ("smallint", $" AND {parameter} BETWEEN -32768 AND 32767"),
            SqlValueType.Integer => ("integer", $" AND {parameter} BETWEEN -2147483648 AND 2147483647"),
            _ => ("bigint", SqlFragment.Empty),
        };
        return Require($"typeof({parameter}) = 'integer'{integer.Range}", parameter, parameter, integer.Name);
    }

    internal static SqlFragment BooleanParameter(SqlFragment parameter) =>
        Require($"{parameter} IN (0, 1)", parameter, parameter, "boolean");

    internal static SqlFragment DoubleParameter(SqlFragment parameter) =>
        Require($"typeof({parameter}) IN ('integer', 'real') OR {LooksNumeric(parameter)}", $"CAST({parameter} AS REAL)", parameter, "double precision");

    /// <summary>Accepts a number, or a decimal that the driver binds as text. PostgreSQL never reads other text as a number.</summary>
    internal static SqlFragment NumericParameter(SqlFragment parameter) =>
        $"(CASE WHEN typeof({parameter}) <> 'text' THEN {parameter} WHEN {LooksNumeric(parameter)} THEN CAST({parameter} AS REAL) "
        + $"ELSE {Raise("parameter is not a decimal number", parameter)} END)";

    /// <summary>
    /// Refuses a <c>double</c> or <c>float</c> in a list of decimals. PostgreSQL converts the whole list to the type of a <c>float</c>,
    /// and SQLite cannot tell the two types apart.
    /// </summary>
    internal static SqlFragment DecimalListParameter(SqlFragment parameter, SqlFragment valueSql) =>
        $"(CASE WHEN typeof({parameter}) = 'real' THEN {Raise("bind a decimal instead of a floating-point parameter in a list", parameter)} ELSE {valueSql} END)";

    /// <summary>SQLite reads a negative <c>LIMIT</c> as no limit and a negative <c>OFFSET</c> as zero. PostgreSQL raises an error.</summary>
    internal static SqlFragment RowCount(SqlFragment sql, string clause, string whenNull) =>
        $"(CASE WHEN {sql} IS NULL THEN {whenNull} WHEN typeof({sql}) = 'integer' AND {sql} >= 0 THEN {sql} ELSE {Raise($"{clause} is not a row count", sql)} END)";

    /// <summary>Checks a row count whose type is known to be an integer.</summary>
    internal static SqlFragment IntegerRowCount(SqlFragment sql, string clause, string whenNull) =>
        $"(CASE WHEN {sql} < 0 THEN {Raise($"{clause} is not a row count", sql)} ELSE coalesce({sql}, {whenNull}) END)";

    /// <summary>Rounds a row count as PostgreSQL does: <c>numeric</c> half away from zero, and <c>double precision</c> half to even.</summary>
    internal static SqlFragment RoundedRowCount(TranslatedExpr count, string clause, string whenNull)
    {
        SqlFragment number = $"CAST({count.Sql} AS REAL)";
        SqlFragment rounded = $"round({number})";
        if (count.Type == SqlValueType.Double)
            rounded = $"(CASE WHEN abs({number} - trunc({number})) = 0.5 THEN 2 * round({number} / 2.0) ELSE {rounded} END)";
        return $"(CASE WHEN {number} IS NULL THEN {whenNull} WHEN {number} < 1e15 AND {rounded} >= 0 THEN CAST({rounded} AS INTEGER) "
            + $"ELSE {Raise($"{clause} is not a row count", number)} END)";
    }

    internal static SqlFragment UuidParameter(SqlFragment parameter) =>
        Require($"lower({parameter}) GLOB '{UuidPattern}'", $"lower({parameter})", parameter, "uuid");

    /// <summary>SQLite moves a day that does not exist into the next month, so the date must stay the same.</summary>
    internal static SqlFragment DateParameter(SqlFragment parameter) =>
        Require($"{parameter} >= '0001' AND date({parameter}) = substr({parameter}, 1, 10)", $"date({parameter})", parameter, "date");

    internal static SqlFragment TemporalParameter(SqlFragment parameter, SqlValueType type)
    {
        const string fullTime = "[0-9][0-9]:[0-9][0-9]:[0-9][0-9].[0-9][0-9][0-9][0-9][0-9][0-9][0-9]";
        var suffix = type == SqlValueType.Timestamptz ? "Z" : string.Empty;
        const string seconds = "'%Y-%m-%dT%H:%M:%S'";
        return $"(CASE WHEN {parameter} IS NULL THEN NULL "
            + $"WHEN {parameter} GLOB '{DatePattern}' AND {parameter} >= '0001' AND date({parameter}) = {parameter} THEN {parameter} || 'T00:00:00.0000000{suffix}' "
            + $"WHEN rtrim({parameter}, 'Z') GLOB '{DatePattern}T{fullTime}' AND {parameter} >= '0001' "
            + $"AND substr({parameter}, 12, 2) < '24' AND strftime({seconds}, substr({parameter}, 1, 19)) = substr({parameter}, 1, 19) THEN rtrim({parameter}, 'Z') || '{suffix}' "
            + $"ELSE {Raise($"parameter is not of type {(type == SqlValueType.Timestamptz ? "timestamptz" : "timestamp")}", parameter)} END)";
    }

    /// <summary>Raises an error when the condition is true: PostgreSQL would fail, or its exact result has too many digits for a double.</summary>
    internal static SqlFragment NumericInRange(SqlFragment failure, SqlFragment valueSql, SqlFragment reportedSql) =>
        $"(CASE WHEN {failure} THEN {Raise("numeric value has too many digits or divides by zero", reportedSql)} ELSE {valueSql} END)";

    /// <summary>Accepts a parameter that a <c>numeric(p, s)</c> holds without rounding.</summary>
    internal static SqlFragment ScaledParameter(SqlFragment parameter, int precision, int scale, bool acceptsReal)
    {
        var power = SqliteScaledNumeric.PowerOfTen(scale);
        SqlFragment real = $"CAST({parameter} AS REAL)";
        var types = acceptsReal ? "'integer', 'real'" : "'integer'";
        return Require(
            $"(typeof({parameter}) IN ({types}) OR {IsExactDecimalText(parameter)}) "
                + $"AND round({real} * {power}) / {power} = {real} AND abs({real}) < {SqliteScaledNumeric.PowerOfTen(precision - scale)}",
            real, parameter, $"numeric({precision}, {scale})");
    }

    /// <summary>Accepts a parameter that keeps its value as a double, so that a comparison is exact.</summary>
    internal static SqlFragment ComparedDecimalParameter(SqlFragment parameter) =>
        $"(CASE WHEN {parameter} IS NULL OR typeof({parameter}) IN ('integer', 'real') THEN {parameter} WHEN {IsExactDecimalText(parameter)} "
        + $"THEN CAST({parameter} AS REAL) ELSE {Raise("parameter is not a number of at most 15 digits", parameter)} END)";

    private static SqlFragment IsExactDecimalText(SqlFragment parameter) =>
        $"(typeof({parameter}) = 'text' AND {LooksNumeric(parameter)} AND length(trim(replace(ltrim({parameter}, '+-'), '.', ''), '0')) <= 15)";

    /// <summary>
    /// Accepts an optional sign and digits with at most one point. PostgreSQL also accepts spaces around the number, an exponent and special
    /// values, which raise an error here. <c>CAST(... AS REAL)</c> would read any other text up to the first wrong character.
    /// </summary>
    private static SqlFragment LooksNumeric(SqlFragment parameter) =>
        $"({parameter} GLOB '*[0-9]*' AND {parameter} NOT GLOB '*[^0-9.+-]*' AND {parameter} NOT GLOB '?*[+-]*' AND {parameter} NOT GLOB '*.*.*')";

    private static SqlFragment Require(SqlFragment condition, SqlFragment valueSql, SqlFragment parameter, string typeName) =>
        $"(CASE WHEN {parameter} IS NULL THEN NULL WHEN {condition} THEN {valueSql} ELSE {Raise($"parameter is not of type {typeName}", parameter)} END)";
}
