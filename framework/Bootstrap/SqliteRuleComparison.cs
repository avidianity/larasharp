using Larasharp.Framework.Database;
using System.Globalization;

namespace Larasharp.Framework.Bootstrap;

/// <summary>Builds SQLite-aware equality and inequality predicates for <see cref="DatabaseRuleChecker"/>.</summary>
internal static class SqliteRuleComparison
{
    internal static SqlQuery Build(SqlQuery col, object? value, bool negate, bool allowAmbiguousTimestamp = false)
    {
        var input = SqliteRuleInput.Classify(value);
        if (input.Kind == SqliteRuleInput.InputKind.Raw)
            return BuildRawComparison(col, value, negate);
        if (input.Kind is SqliteRuleInput.InputKind.Guid or SqliteRuleInput.InputKind.TimeOnly)
            return BuildInComparison(col, input.Candidates!, negate);
        return WrapNegation(col, BuildCompoundMatch(col, input, allowAmbiguousTimestamp), negate);
    }

    private static SqlQuery BuildCompoundMatch(SqlQuery col, SqliteRuleInput input, bool allowAmbiguousTimestamp) =>
        input.Kind switch
        {
            SqliteRuleInput.InputKind.NeverMatch => SqlQuery.Raw("0 = 1"),
            SqliteRuleInput.InputKind.StringBool or SqliteRuleInput.InputKind.StringNumeric => BuildStringAgainstCellTypes(col, input),
            SqliteRuleInput.InputKind.ClrBool => BuildClrBoolComparison(col, input.BoolValue),
            SqliteRuleInput.InputKind.ClrNumeric => BuildClrNumericComparison(col, input),
            SqliteRuleInput.InputKind.UtcTimestamp => BuildTimestampComparison(col, input.Timestamp, isUtc: true, input.RawText),
            _ => BuildLocalOrAmbiguousTimestamp(col, input, allowAmbiguousTimestamp),
        };

    private static SqlQuery BuildRawComparison(SqlQuery col, object? value, bool negate)
    {
        var parameter = SqlQuery.Parameter(value);
        return negate ? SqlQuery.From($"{col} <> {parameter}") : SqlQuery.From($"{col} = {parameter}");
    }

    private static SqlQuery BuildInComparison(SqlQuery col, object[] candidates, bool negate)
    {
        var list = SqlQuery.In(candidates);
        return negate ? SqlQuery.From($"{col} NOT IN {list}") : SqlQuery.From($"{col} IN {list}");
    }

    private static SqlQuery WrapNegation(SqlQuery col, SqlQuery match, bool negate) =>
        negate ? SqlQuery.From($"({col} IS NOT NULL AND NOT ({match}))") : match;

    private static SqlQuery BuildStringAgainstCellTypes(SqlQuery col, SqliteRuleInput input)
    {
        var numericBranch = BuildNumericCellMatch(col, input.IntegerParam, input.RealParam!);
        return SqlQuery.From(
            $"((typeof({col}) = 'text' AND {col} = {SqlQuery.Parameter(input.RawText!)}) OR {numericBranch})");
    }

    private static SqlQuery BuildNumericCellMatch(SqlQuery col, SqlQuery? integerParam, SqlQuery realParam) =>
        integerParam is { } exactInt
            ? SqlQuery.From($"((typeof({col}) = 'integer' AND {col} = {exactInt}) OR (typeof({col}) = 'real' AND {col} = {realParam}))")
            : SqlQuery.From($"(typeof({col}) = 'real' AND {col} = {realParam})");

    private static SqlQuery BuildClrBoolComparison(SqlQuery col, bool flag)
    {
        var intValue = flag ? 1 : 0;
        var textCandidates = flag
            ? new object[] { "1", "true", "True", "TRUE" }
            : new object[] { "0", "false", "False", "FALSE" };
        return SqlQuery.From(
            $"((typeof({col}) = 'text' AND {col} IN {SqlQuery.In(textCandidates)}) OR (typeof({col}) IN ('integer', 'real') AND {col} = {SqlQuery.Parameter(intValue)}))");
    }

    private static SqlQuery BuildClrNumericComparison(SqlQuery col, SqliteRuleInput input)
    {
        var numericBranch = BuildNumericCellMatch(col, input.IntegerParam, input.RealParam!);
        var textBranch = BuildClrNumericTextMatch(col, input);
        return SqlQuery.From($"({textBranch} OR {numericBranch})");
    }

    private static SqlQuery BuildClrNumericTextMatch(SqlQuery col, SqliteRuleInput input)
    {
        SqlQuery canonicalMatch;
        if (input.Canonical is null)
        {
            canonicalMatch = SqlQuery.From($"(typeof({col}) = 'text' AND {col} = {SqlQuery.Parameter(input.RawText!)})");
        }
        else if (input.HasDot)
        {
            var lo = SqlQuery.Parameter(input.Canonical);
            var hi = SqlQuery.Parameter(input.Canonical + "1");
            canonicalMatch = SqlQuery.From(
                $"(typeof({col}) = 'text' AND {col} >= {lo} AND {col} < {hi} AND rtrim({col}, '0') = {lo})");
        }
        else
        {
            var exact = SqlQuery.Parameter(input.Canonical);
            var dotLo = SqlQuery.Parameter(input.Canonical + ".0");
            var dotHi = SqlQuery.Parameter(input.Canonical + ".1");
            var dotPrefix = SqlQuery.Parameter(input.Canonical + ".");
            canonicalMatch = SqlQuery.From(
                $"((typeof({col}) = 'text' AND {col} = {exact}) OR (typeof({col}) = 'text' AND {col} >= {dotLo} AND {col} < {dotHi} AND rtrim({col}, '0') = {dotPrefix}))");
        }

        return input.IsClrDouble
            ? SqlQuery.From($"((typeof({col}) = 'text' AND {col} = {input.RealParam!}) OR {canonicalMatch})")
            : canonicalMatch;
    }

    private static SqlQuery BuildLocalOrAmbiguousTimestamp(SqlQuery col, SqliteRuleInput input, bool allowAmbiguousTimestamp)
    {
        if (!input.IsAmbiguous || !allowAmbiguousTimestamp)
            return BuildTimestampComparison(col, input.Timestamp, isUtc: false, input.RawText);

        var utcValue = DateTime.SpecifyKind(input.Timestamp, DateTimeKind.Utc);
        var candidates = new List<string>(14);
        AddLocalCandidates(candidates, input.Timestamp);
        AddUtcCandidates(candidates, utcValue);
        if (input.RawText is not null && !candidates.Contains(input.RawText, StringComparer.Ordinal))
            candidates.Add(input.RawText);

        var list = SqlQuery.In(candidates);
        if (input.Timestamp.Ticks % TimeSpan.TicksPerMillisecond != 0)
            return SqlQuery.From($"{col} IN {list}");

        var localFallback = BuildTimestampFallback(col, input.Timestamp, isUtc: false);
        var utcFallback = BuildTimestampFallback(col, utcValue, isUtc: true);
        return SqlQuery.From($"({col} IN {list} OR {localFallback} OR {utcFallback})");
    }

    private static SqlQuery BuildTimestampComparison(SqlQuery col, DateTime value, bool isUtc, string? rawText)
    {
        var candidates = new List<string>(8);
        if (isUtc)
            AddUtcCandidates(candidates, value);
        else
            AddLocalCandidates(candidates, value);
        if (rawText is not null && !candidates.Contains(rawText, StringComparer.Ordinal))
            candidates.Add(rawText);

        var list = SqlQuery.In(candidates);
        if (value.Ticks % TimeSpan.TicksPerMillisecond != 0)
            return SqlQuery.From($"{col} IN {list}");

        return SqlQuery.From($"({col} IN {list} OR {BuildTimestampFallback(col, value, isUtc)})");
    }

    private static SqlQuery BuildTimestampFallback(SqlQuery col, DateTime value, bool isUtc)
    {
        var formatted = value.ToString(isUtc ? "yyyy-MM-ddTHH:mm:ss.fffZ" : "yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture);
        var (rangeStart, rangeEnd) = GetTimestampRangeBounds(value, isUtc);
        return isUtc
            ? SqlQuery.From(
                $"(typeof({col}) = 'text' AND {col} >= {SqlQuery.Parameter(rangeStart)} AND {col} < {SqlQuery.Parameter(rangeEnd)} AND ({col} GLOB '????-??-??[T ]*Z' OR {col} GLOB '????-??-??[T ]*[+-][0-9][0-9]:[0-9][0-9]') AND NOT ({col} GLOB '*.*[0-9][0-9][0-9][0-9]*') AND strftime('%Y-%m-%dT%H:%M:%fZ', {col}) = {SqlQuery.Parameter(formatted)})")
            : SqlQuery.From(
                $"(typeof({col}) = 'text' AND {col} >= {SqlQuery.Parameter(rangeStart)} AND {col} < {SqlQuery.Parameter(rangeEnd)} AND {col} GLOB '????-??-??[T ][0-9][0-9]:[0-9][0-9]*' AND NOT ({col} GLOB '*[Zz]') AND NOT ({col} GLOB '*[+-][0-9][0-9]:[0-9][0-9]') AND NOT ({col} GLOB '*.*[0-9][0-9][0-9][0-9]*') AND strftime('%Y-%m-%dT%H:%M:%f', {col}) = {SqlQuery.Parameter(formatted)})");
    }

    private static (string Start, string End) GetTimestampRangeBounds(DateTime value, bool isUtc)
    {
        if (isUtc)
        {
            var start = value > DateTime.MinValue.AddHours(14)
                ? value.AddHours(-14).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                : "0001-01-01";
            var end = value < DateTime.MaxValue.AddHours(-38)
                ? value.AddHours(14).Date.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                : "9999-12-32";
            return (start, end);
        }

        var localStart = value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " ";
        var localEnd = value.Date < DateTime.MaxValue.Date
            ? value.Date.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : "9999-12-32";
        return (localStart, localEnd);
    }

    private static void AddUtcCandidates(List<string> candidates, DateTime utc)
    {
        candidates.Add(utc.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture));
        candidates.Add(utc.ToString("yyyy-MM-ddTHH:mm:ss.fffffff+00:00", CultureInfo.InvariantCulture));
        if (utc.Ticks % TimeSpan.TicksPerMillisecond == 0)
            candidates.Add(utc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture));
        if (utc.Ticks % TimeSpan.TicksPerSecond == 0)
            candidates.Add(utc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
        if (utc.Second == 0 && utc.Ticks % TimeSpan.TicksPerMinute == 0)
            candidates.Add(utc.ToString("yyyy-MM-ddTHH:mmZ", CultureInfo.InvariantCulture));
    }

    private static void AddLocalCandidates(List<string> candidates, DateTime local)
    {
        candidates.Add(local.ToString("yyyy-MM-ddTHH:mm:ss.fffffff", CultureInfo.InvariantCulture));
        candidates.Add(local.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture));
        if (local.Ticks % TimeSpan.TicksPerMillisecond == 0)
        {
            candidates.Add(local.ToString("yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture));
            candidates.Add(local.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture));
        }
        if (local.Ticks % TimeSpan.TicksPerSecond == 0)
        {
            candidates.Add(local.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture));
            candidates.Add(local.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
        }
        if (local.Second == 0 && local.Ticks % TimeSpan.TicksPerMinute == 0)
        {
            candidates.Add(local.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture));
            candidates.Add(local.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        }
    }
}
