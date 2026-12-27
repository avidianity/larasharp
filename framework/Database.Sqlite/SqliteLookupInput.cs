using System.Globalization;
using System.Text.RegularExpressions;

namespace Larasharp.Framework.Database;

/// <summary>Classifies the value of a lookup once, because SQLite compares each cell by its own type.</summary>
internal readonly partial struct SqliteLookupInput
{
    private static readonly string[] TimeOnlyFormats =
    [
        "HH:mm",
        "HH:mm:ss",
        "HH:mm:ss.f",
        "HH:mm:ss.ff",
        "HH:mm:ss.fff",
        "HH:mm:ss.ffff",
        "HH:mm:ss.fffff",
        "HH:mm:ss.ffffff",
        "HH:mm:ss.fffffff",
    ];

    internal InputKind Kind { get; private init; }
    internal object[]? Candidates { get; private init; }
    internal string? RawText { get; private init; }
    internal string? Canonical { get; private init; }
    internal SqlQuery? IntegerParam { get; private init; }
    internal SqlQuery? RealParam { get; private init; }
    internal DateTime Timestamp { get; private init; }
    internal bool BoolValue { get; private init; }
    internal bool HasDot { get; private init; }
    internal bool IsClrDouble { get; private init; }
    internal bool IsAmbiguous { get; private init; }

    internal static SqliteLookupInput Classify(object? value) =>
        value switch
        {
            null => Raw(),
            bool flag => ForClrBool(flag),
            Guid guid => ForGuid(BuildGuidCandidates(guid, includeUndashed: true, rawText: null)),
            DateTimeOffset dto => ForUtcTimestamp(dto.UtcDateTime, rawText: null),
            DateTime dt => dt.Kind == DateTimeKind.Unspecified
                ? ForLocalTimestamp(dt, rawText: null, isAmbiguous: false)
                : ForUtcTimestamp(dt.ToUniversalTime(), rawText: null),
            TimeOnly time => ForTimeOnly(BuildTimeOnlyCandidates(time, rawText: null)),
            string text => ClassifyString(text),
            _ => ClassifyNumericOrRaw(value),
        };

    private static SqliteLookupInput ClassifyNumericOrRaw(object value)
    {
        if (value is Enum enumValue)
            value = Convert.ChangeType(enumValue, Enum.GetUnderlyingType(enumValue.GetType()), CultureInfo.InvariantCulture);
        var code = Type.GetTypeCode(value.GetType());
        if (code is >= TypeCode.SByte and <= TypeCode.Int64)
            return ClassifySignedLong(Convert.ToInt64(value, CultureInfo.InvariantCulture));
        return code switch
        {
            TypeCode.UInt64 => ClassifyUnsignedLong((ulong)value),
            TypeCode.Decimal => ClassifyDecimal((decimal)value),
            TypeCode.Single => ClassifyDouble((float)value),
            TypeCode.Double => ClassifyDouble((double)value),
            _ => Raw(),
        };
    }

    private static SqliteLookupInput ClassifySignedLong(long value) =>
        ForClrNumeric(
            SqlQuery.Parameter(value),
            SqlQuery.Parameter((double)value),
            value.ToString(CultureInfo.InvariantCulture),
            hasDot: false,
            isClrDouble: false);

    private static SqliteLookupInput ClassifyUnsignedLong(ulong value)
    {
        var integerParam = value <= (ulong)long.MaxValue ? SqlQuery.Parameter((long)value) : (SqlQuery?)null;
        return ForClrNumeric(
            integerParam,
            SqlQuery.Parameter((double)value),
            value.ToString(CultureInfo.InvariantCulture),
            hasDot: false,
            isClrDouble: false);
    }

    private static SqliteLookupInput ClassifyDecimal(decimal value)
    {
        var normalized = value == 0m ? 0m : value;
        var canonical = TrimTrailingDecimalZeros(normalized.ToString(CultureInfo.InvariantCulture));
        var hasDot = canonical.Contains('.', StringComparison.Ordinal);
        var integerParam = BuildIntegerParameter(normalized, hasDot);
        return ForClrNumeric(integerParam, SqlQuery.Parameter((double)normalized), canonical, hasDot, isClrDouble: false);
    }

    private static SqliteLookupInput ClassifyDouble(double value)
    {
        if (double.IsNaN(value))
            return NeverMatch();
        if (!double.IsFinite(value))
            return Raw();
        var normalized = value == 0d ? 0d : value;
        var isWholeLong = normalized >= long.MinValue && normalized < 9223372036854775808.0 && Math.Truncate(normalized) == normalized;
        var integerParam = isWholeLong ? SqlQuery.Parameter((long)normalized) : (SqlQuery?)null;
        var realParam = SqlQuery.Parameter(normalized);
        var text = normalized.ToString("R", CultureInfo.InvariantCulture);
        if (text.Contains('E', StringComparison.OrdinalIgnoreCase))
            return ForClrNumeric(integerParam, realParam, canonical: null, hasDot: false, isClrDouble: true, exactText: text);
        var canonical = TrimTrailingDecimalZeros(text);
        return ForClrNumeric(integerParam, realParam, canonical, canonical.Contains('.', StringComparison.Ordinal), isClrDouble: true);
    }

    private static SqliteLookupInput ClassifyString(string text)
    {
        if (TryGetGuidCandidates(text) is { } guidCandidates)
            return ForGuid(guidCandidates);
        if (TryParseBooleanText(text, out var boolInt))
            return ForStringBool(text, SqlQuery.Parameter(boolInt), SqlQuery.Parameter((double)boolInt));
        if (TryParseIsoTimestampWithOffset(text, out var parsedDto))
            return ForUtcTimestamp(parsedDto.UtcDateTime, text);
        if (TryParseIsoTimestampWithoutOffset(text, out var parsedLocal))
            return ForLocalTimestamp(parsedLocal, text, isAmbiguous: true);
        if (TryParseIsoTimeOnly(text, out var parsedTime))
            return ForTimeOnly(BuildTimeOnlyCandidates(parsedTime, text));
        if (TryParseNumericText(text, out var integerParam, out var realParam))
            return ForStringNumeric(text, integerParam, realParam);
        return Raw();
    }

    private static object[]? TryGetGuidCandidates(string text)
    {
        if (Guid.TryParseExact(text, "D", out var dashed))
            return BuildGuidCandidates(dashed, includeUndashed: true, text);
        if (Guid.TryParseExact(text, "B", out var braced))
            return BuildGuidCandidates(braced, includeUndashed: true, text);
        if (text.Length == 32 && Guid.TryParseExact(text, "N", out var undashed))
            return BuildGuidCandidates(undashed, includeUndashed: false, text);
        return null;
    }

    private static object[] BuildGuidCandidates(Guid guid, bool includeUndashed, string? rawText)
    {
        var lowerD = guid.ToString("D");
        var upperD = lowerD.ToUpperInvariant();
        var candidates = new List<object>(7)
        {
            upperD,
            lowerD,
            guid.ToByteArray(),
            guid.ToByteArray(bigEndian: true),
        };
        if (includeUndashed)
        {
            var lowerN = guid.ToString("N");
            candidates.Add(lowerN.ToUpperInvariant());
            candidates.Add(lowerN);
        }
        if (rawText is not null && !candidates.Contains(rawText))
            candidates.Add(rawText);
        return [.. candidates];
    }

    private static object[] BuildTimeOnlyCandidates(TimeOnly time, string? rawText)
    {
        var full = time.ToString("HH:mm:ss.fffffff", CultureInfo.InvariantCulture);
        var candidates = new List<object>(5) { full };
        var trimmed = TrimTrailingDecimalZeros(full);
        if (!string.Equals(trimmed, full, StringComparison.Ordinal))
            candidates.Add(trimmed);
        if (time.Ticks % TimeSpan.TicksPerSecond == 0)
            candidates.Add(time.ToString("HH:mm:ss", CultureInfo.InvariantCulture));
        if (time.Second == 0 && time.Ticks % TimeSpan.TicksPerMinute == 0)
            candidates.Add(time.ToString("HH:mm", CultureInfo.InvariantCulture));
        if (rawText is not null && !candidates.Contains(rawText))
            candidates.Add(rawText);
        return [.. candidates];
    }

    private static bool TryParseBooleanText(string text, out int intValue)
    {
        if (text.Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            intValue = 1;
            return true;
        }
        if (text.Equals("false", StringComparison.OrdinalIgnoreCase))
        {
            intValue = 0;
            return true;
        }
        intValue = 0;
        return false;
    }

    private static bool TryParseNumericText(string text, out SqlQuery? integerParam, out SqlQuery realParam)
    {
        integerParam = null;
        realParam = SqlQuery.Empty;
        if (text.Length == 0 || char.IsWhiteSpace(text[0]) || char.IsWhiteSpace(text[^1]))
            return false;
        if (!decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var dec))
            return false;
        var normalized = dec == 0m ? 0m : dec;
        var hasFraction = decimal.Truncate(normalized) != normalized;
        integerParam = BuildIntegerParameter(normalized, hasFraction);
        realParam = SqlQuery.Parameter((double)normalized);
        return true;
    }

    private static SqlQuery? BuildIntegerParameter(decimal normalized, bool hasFraction) =>
        !hasFraction && normalized >= long.MinValue && normalized <= long.MaxValue
            ? SqlQuery.Parameter((long)normalized)
            : null;

    private static bool TryParseIsoTimestampWithOffset(string text, out DateTimeOffset result)
    {
        result = default;
        return IsoTimestampWithOffsetPattern().IsMatch(text)
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out result);
    }

    private static bool TryParseIsoTimestampWithoutOffset(string text, out DateTime result)
    {
        result = default;
        return IsoTimestampWithoutOffsetPattern().IsMatch(text)
            && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out result);
    }

    private static bool TryParseIsoTimeOnly(string text, out TimeOnly result)
    {
        result = default;
        if (text.Length < 5 || text[2] != ':')
            return false;
        return TimeOnly.TryParseExact(text, TimeOnlyFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out result);
    }

    private static string TrimTrailingDecimalZeros(string text)
    {
        if (!text.Contains('.', StringComparison.Ordinal))
            return text;
        var trimmed = text.TrimEnd('0');
        return trimmed.Length > 0 && trimmed[^1] == '.' ? trimmed[..^1] : trimmed;
    }

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}[Tt ]\d{2}:\d{2}(?::\d{2}(?:\.\d{1,7})?)?(?:[Zz]|[+-]\d{2}(?::?\d{2})?)$", RegexOptions.CultureInvariant)]
    private static partial Regex IsoTimestampWithOffsetPattern();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}[Tt ]\d{2}:\d{2}(?::\d{2}(?:\.\d{1,7})?)?$", RegexOptions.CultureInvariant)]
    private static partial Regex IsoTimestampWithoutOffsetPattern();

    private static SqliteLookupInput Raw() => new() { Kind = InputKind.Raw };
    private static SqliteLookupInput NeverMatch() => new() { Kind = InputKind.NeverMatch };
    private static SqliteLookupInput ForGuid(object[] candidates) => new() { Kind = InputKind.Guid, Candidates = candidates };
    private static SqliteLookupInput ForTimeOnly(object[] candidates) => new() { Kind = InputKind.TimeOnly, Candidates = candidates };
    private static SqliteLookupInput ForStringBool(string rawText, SqlQuery integerParam, SqlQuery realParam) =>
        new() { Kind = InputKind.StringBool, RawText = rawText, IntegerParam = integerParam, RealParam = realParam };
    private static SqliteLookupInput ForStringNumeric(string rawText, SqlQuery? integerParam, SqlQuery realParam) =>
        new() { Kind = InputKind.StringNumeric, RawText = rawText, IntegerParam = integerParam, RealParam = realParam };
    private static SqliteLookupInput ForClrBool(bool value) => new() { Kind = InputKind.ClrBool, BoolValue = value };
    private static SqliteLookupInput ForClrNumeric(SqlQuery? integerParam, SqlQuery realParam, string? canonical, bool hasDot, bool isClrDouble, string? exactText = null) =>
        new() { Kind = InputKind.ClrNumeric, IntegerParam = integerParam, RealParam = realParam, Canonical = canonical, HasDot = hasDot, IsClrDouble = isClrDouble, RawText = exactText };
    private static SqliteLookupInput ForUtcTimestamp(DateTime utc, string? rawText) =>
        new() { Kind = InputKind.UtcTimestamp, Timestamp = utc, RawText = rawText };
    private static SqliteLookupInput ForLocalTimestamp(DateTime local, string? rawText, bool isAmbiguous) =>
        new() { Kind = InputKind.LocalTimestamp, Timestamp = local, RawText = rawText, IsAmbiguous = isAmbiguous };

    internal enum InputKind
    {
        Raw,
        NeverMatch,
        Guid,
        TimeOnly,
        StringBool,
        StringNumeric,
        ClrBool,
        ClrNumeric,
        UtcTimestamp,
        LocalTimestamp,
    }
}
