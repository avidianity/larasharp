using Larasharp.Framework.Support;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Larasharp.Framework.Validation;

/// <summary>Parses PCRE-delimited regular expressions, PHP/CLR date formats, numeric comparisons, and date targets.</summary>
internal static class RulePattern
{
    private static readonly char[] Delimiters = ['/', '#', '~', '%', '!', '@'];
    private static readonly string[] DotNetTokens = ["yyyy", "MM", "dd", "HH", "mm", "ss", "fff", "tt", "zzz"];

    private static readonly HashSet<Type> IntegerTypes =
    [
        typeof(byte), typeof(sbyte), typeof(short), typeof(ushort),
        typeof(int), typeof(uint), typeof(long), typeof(ulong),
    ];

    private static readonly HashSet<Type> NumericTypes =
    [
        typeof(byte), typeof(sbyte), typeof(short), typeof(ushort),
        typeof(int), typeof(uint), typeof(long), typeof(ulong),
        typeof(float), typeof(double), typeof(decimal),
    ];

    private static readonly Dictionary<char, string> PhpDateTokens = new()
    {
        ['Y'] = "yyyy",
        ['y'] = "yy",
        ['m'] = "MM",
        ['n'] = "M",
        ['M'] = "MMM",
        ['F'] = "MMMM",
        ['d'] = "dd",
        ['j'] = "d",
        ['D'] = "ddd",
        ['l'] = "dddd",
        ['H'] = "HH",
        ['G'] = "H",
        ['h'] = "hh",
        ['g'] = "h",
        ['i'] = "mm",
        ['s'] = "ss",
        ['u'] = "ffffff",
        ['v'] = "fff",
        ['A'] = "tt",
        ['a'] = "tt",
        ['P'] = "zzz",
        ['O'] = "zzz",
        ['T'] = "K",
    };

    public static bool IsIntegerType(Type type) => IntegerTypes.Contains(type);

    public static bool IsNumericType(Type type) => NumericTypes.Contains(type);

    public static (string Pattern, RegexOptions Options) ParseRegex(string raw)
    {
        var trimmed = raw.Trim();
        if (trimmed.Length >= 2 && Delimiters.Contains(trimmed[0]))
        {
            var closing = FindClosingDelimiter(trimmed, trimmed[0]);
            if (closing > 0)
            {
                return (trimmed[1..closing], ParseRegexFlags(trimmed[(closing + 1)..]));
            }
        }

        return (trimmed, RegexOptions.None);
    }

    public static string ToDotNetDateFormat(string format)
    {
        if (DotNetTokens.Any(token => format.Contains(token, StringComparison.Ordinal)))
        {
            return format;
        }

        var builder = new StringBuilder(format.Length + 8);
        for (var i = 0; i < format.Length; i++)
        {
            if (format[i] == '\\' && i + 1 < format.Length)
            {
                builder.Append('\'').Append(format[++i]).Append('\'');
            }
            else
            {
                builder.Append(PhpDateTokens.TryGetValue(format[i], out var mapped) ? mapped : format[i].ToString());
            }
        }

        return builder.ToString();
    }

    public static bool HasPhpOffsetWithoutColon(string format)
    {
        if (DotNetTokens.Any(token => format.Contains(token, StringComparison.Ordinal)))
        {
            return false;
        }

        for (var i = 0; i < format.Length; i++)
        {
            if (format[i] == '\\' && i + 1 < format.Length)
            {
                i++;
                continue;
            }

            if (format[i] == 'O')
            {
                return true;
            }
        }

        return false;
    }

    public static bool TryCompareToDecimal(object value, decimal expected, out int order)
    {
        if (value is double d) return CompareDoubleToDecimal(d, expected, out order);
        if (value is float f) return CompareDoubleToDecimal(WidenShortest(f), expected, out order);
        if (TryToDecimalSafe(value, out var actual))
        {
            order = actual.CompareTo(expected);
            return true;
        }

        if (TryToFiniteDouble(value, out var dbl))
        {
            return CompareDoubleToDecimal(dbl, expected, out order);
        }

        order = 0;
        return false;
    }

    public static bool TryCompareNumbers(object left, object right, out int order)
    {
        if (TryToDecimalSafe(left, out var leftDec) && TryToDecimalSafe(right, out var rightDec))
        {
            order = leftDec.CompareTo(rightDec);
            return true;
        }

        if (TryToFiniteDouble(left, out var leftDbl) && TryToFiniteDouble(right, out var rightDbl))
        {
            order = leftDbl.CompareTo(rightDbl);
            return true;
        }

        order = 0;
        return false;
    }

    public static bool TryToFiniteDouble(object value, out double result)
    {
        if (value is string s)
        {
            return double.TryParse(s, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out result)
                && double.IsFinite(result);
        }

        if (IsNumericType(value.GetType()))
        {
            result = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            return double.IsFinite(result);
        }

        result = 0;
        return false;
    }

    public static bool TryToDecimalSafe(object value, out decimal result)
    {
        if (value is decimal d) { result = d; return true; }
        if (value is double dbl) return TryFloatToDecimal(dbl, out result);
        if (value is float flt) return TryFloatToDecimal(WidenShortest(flt), out result);
        if (IsIntegerType(value.GetType())) { result = Convert.ToDecimal(value, CultureInfo.InvariantCulture); return true; }
        if (value is string s) return decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out result);
        result = 0m;
        return false;
    }

    public static bool TryParseDate(object? value, out DateTimeOffset parsed)
    {
        if (value is DateTimeOffset dto) { parsed = dto; return true; }
        if (value is DateTime dt)
        {
            parsed = new DateTimeOffset(DateTime.SpecifyKind(dt, dt.Kind == DateTimeKind.Unspecified ? DateTimeKind.Utc : dt.Kind));
            return true;
        }

        if (value is DateOnly dateOnly)
        {
            parsed = new DateTimeOffset(dateOnly.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            return true;
        }

        if (value is string text && !string.IsNullOrWhiteSpace(text))
        {
            return TryParseDateText(text.Trim(), out parsed);
        }

        parsed = default;
        return false;
    }

    public static bool TryResolveDateTarget(object? instance, string target, out DateTimeOffset resolved)
    {
        if (TryResolveRelativeDate(target, out resolved)) return true;
        if (FieldAccessor.TryGetValue(instance, target, out var sibling) && TryParseDate(sibling, out resolved)) return true;
        return TryParseDateText(target, out resolved);
    }

    public static bool CompareDates(DateTimeOffset actual, DateTimeOffset expected, string op) => op switch
    {
        "after" => actual > expected,
        "after_or_equal" => actual >= expected,
        "before" => actual < expected,
        "before_or_equal" => actual <= expected,
        "date_equals" => actual.Date == expected.Date,
        _ => false,
    };

    public static bool IsDateLiteralOrKeyword(string target) =>
        TryResolveRelativeDate(target, out _) || TryParseDateText(target, out _);

    /// <summary>Widens <c>0.1f</c> to <c>0.1</c>; a cast gives <c>0.10000000149011612</c>.</summary>
    private static double WidenShortest(float number) =>
        float.IsInteger(number) ? number : double.Parse(number.ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    private static bool TryFloatToDecimal(double dbl, out decimal result)
    {
        if (!double.IsFinite(dbl) || dbl <= (double)decimal.MinValue || dbl >= (double)decimal.MaxValue)
        {
            result = 0m;
            return false;
        }

        result = Number.ToDecimal(dbl);
        return true;
    }

    private static bool TryResolveRelativeDate(string target, out DateTimeOffset resolved)
    {
        var today = DateTimeOffset.UtcNow.Date;
        DateTimeOffset? matched = target.ToUpperInvariant() switch
        {
            "TODAY" => new DateTimeOffset(today, TimeSpan.Zero),
            "TOMORROW" => new DateTimeOffset(today.AddDays(1), TimeSpan.Zero),
            "YESTERDAY" => new DateTimeOffset(today.AddDays(-1), TimeSpan.Zero),
            "NOW" => DateTimeOffset.UtcNow,
            _ => null,
        };
        resolved = matched.GetValueOrDefault();
        return matched.HasValue;
    }

    private static bool CompareDoubleToDecimal(double actual, decimal expected, out int order)
    {
        if (!double.IsFinite(actual)) { order = 0; return false; }
        if (actual >= (double)decimal.MaxValue) { order = 1; return true; }
        if (actual <= (double)decimal.MinValue) { order = -1; return true; }
        order = Number.ToDecimal(actual).CompareTo(expected);
        return true;
    }

    private static bool TryParseDateText(string text, out DateTimeOffset parsed)
    {
        if (DateOnly.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateOnly))
        {
            parsed = new DateTimeOffset(dateOnly.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            return true;
        }

        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out parsed);
    }

    private static int FindClosingDelimiter(string raw, char delimiter)
    {
        for (var i = raw.Length - 1; i > 0; i--)
        {
            if (raw[i] == delimiter && !IsEscaped(raw, i)) return i;
        }

        return -1;
    }

    private static bool IsEscaped(string text, int index)
    {
        var backslashes = 0;
        for (var i = index - 1; i >= 0 && text[i] == '\\'; i--) backslashes++;
        return backslashes % 2 == 1;
    }

    private static RegexOptions ParseRegexFlags(string flags)
    {
        var options = RegexOptions.None;
        foreach (var ch in flags)
        {
            options |= ch switch
            {
                'i' => RegexOptions.IgnoreCase,
                'm' => RegexOptions.Multiline,
                's' => RegexOptions.Singleline,
                'x' => RegexOptions.IgnorePatternWhitespace,
                _ => RegexOptions.None,
            };
        }

        return options;
    }
}
