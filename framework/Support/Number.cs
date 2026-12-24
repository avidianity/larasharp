using System.Globalization;

namespace Larasharp.Framework.Support;

public static class Number
{
    private static readonly string[] FileSizeUnits = ["B", "KB", "MB", "GB", "TB", "PB", "EB"];
    private static readonly (string Short, string Long)[] HumanUnits =
    [
        (string.Empty, string.Empty),
        ("K", " thousand"),
        ("M", " million"),
        ("B", " billion"),
        ("T", " trillion"),
        ("Q", " quadrillion"),
    ];

    public static string Format(
        decimal number,
        int? precision = null,
        int? maxPrecision = null,
        CultureInfo? culture = null)
    {
        ValidatePrecision(precision, maxPrecision);
        var formatProvider = culture ?? CultureInfo.InvariantCulture;

        if (maxPrecision is { } max)
        {
            var min = precision ?? 0;
            var pattern = max == 0
                ? "#,##0"
                : "#,##0." + new string('0', min) + new string('#', max - min);
            return number.ToString(pattern, formatProvider);
        }

        if (precision is { } exact)
            return number.ToString($"N{exact}", formatProvider);

        return number.ToString("#,##0.#############################", formatProvider);
    }

    public static string Percentage(
        decimal number,
        int precision = 0,
        int? maxPrecision = null,
        CultureInfo? culture = null)
    {
        var formatProvider = culture ?? CultureInfo.InvariantCulture;
        return Format(number, precision, maxPrecision, formatProvider) + formatProvider.NumberFormat.PercentSymbol;
    }

    public static string Currency(decimal number, string currency = "USD", CultureInfo? culture = null)
    {
        ArgumentNullException.ThrowIfNull(currency);
        if (currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper))
            throw new ArgumentException("Expected a three-letter uppercase currency.", nameof(currency));

        var formatProvider = culture ?? CultureInfo.InvariantCulture;
        var sign = number < 0m ? formatProvider.NumberFormat.NegativeSign : string.Empty;
        var formatted = Format(Math.Abs(number), 2, null, formatProvider);
        var prefix = CurrencyPrefix(currency);
        return $"{sign}{prefix}{formatted}";
    }

    public static string Currency(Money money, CultureInfo? culture = null)
    {
        ArgumentNullException.ThrowIfNull(money);
        return Currency(money.Amount, money.Currency, culture);
    }

    /// <summary>
    /// Converts to the shortest decimal that identifies the value, so that <c>19.99</c> stays <c>19.99</c>.
    /// A cast gives <c>19.989999999999998436805981328</c> instead. Whole numbers convert exactly.
    /// </summary>
    /// <exception cref="OverflowException">The value is not finite or does not fit in a decimal.</exception>
    public static decimal ToDecimal(double number) =>
        double.IsInteger(number) || !double.IsFinite(number) ? (decimal)number : ParseShortest(number.ToString("R", CultureInfo.InvariantCulture));

    /// <inheritdoc cref="ToDecimal(double)"/>
    public static decimal ToDecimal(float number) =>
        float.IsInteger(number) || !float.IsFinite(number) ? (decimal)number : ParseShortest(number.ToString("R", CultureInfo.InvariantCulture));

    public static string FileSize(long bytes, int precision = 0, int? maxPrecision = null)
    {
        ValidatePrecision(precision, maxPrecision);
        var value = (decimal)bytes;
        var unit = 0;

        while (Math.Abs(value) >= 1024m && unit < FileSizeUnits.Length - 1)
        {
            value /= 1024m;
            unit++;
        }

        return $"{Format(value, precision, maxPrecision, CultureInfo.InvariantCulture)} {FileSizeUnits[unit]}";
    }

    public static string Abbreviate(
        decimal number,
        int precision = 0,
        int? maxPrecision = null,
        CultureInfo? culture = null) =>
        ForHumans(number, precision, maxPrecision, abbreviate: true, culture);

    public static string ForHumans(
        decimal number,
        int precision = 0,
        int? maxPrecision = null,
        bool abbreviate = false,
        CultureInfo? culture = null)
    {
        ValidatePrecision(precision, maxPrecision);
        var value = number;
        var unit = 0;

        while (Math.Abs(value) >= 1000m && unit < HumanUnits.Length - 1)
        {
            value /= 1000m;
            unit++;
        }

        var suffix = abbreviate ? HumanUnits[unit].Short : HumanUnits[unit].Long;
        return Format(value, precision, maxPrecision, culture) + suffix;
    }

    public static string Ordinal(long number)
    {
        var abs = Math.Abs((decimal)number);
        var mod100 = abs % 100;
        var suffix = mod100 is >= 11 and <= 13
            ? "th"
            : (abs % 10) switch
            {
                1 => "st",
                2 => "nd",
                3 => "rd",
                _ => "th",
            };
        return number.ToString(CultureInfo.InvariantCulture) + suffix;
    }

    public static IReadOnlyList<(decimal Lower, decimal Upper)> Pairs(
        decimal to,
        decimal by,
        decimal start = 0m,
        decimal offset = 1m)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(by, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThan(to, start);

        var pairs = new List<(decimal Lower, decimal Upper)>();
        var lower = start;

        while (lower < to)
        {
            var next = lower + by;
            var upper = next >= to ? to : Math.Max(lower, next - offset);
            pairs.Add((lower, upper));
            lower = next;
        }

        return pairs;
    }

    private static decimal ParseShortest(string text) => decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

    private static void ValidatePrecision(int? precision, int? maxPrecision)
    {
        if (precision is < 0)
            throw new ArgumentOutOfRangeException(nameof(precision), precision, "Precision cannot be negative.");
        if (maxPrecision is < 0)
            throw new ArgumentOutOfRangeException(nameof(maxPrecision), maxPrecision, "Max precision cannot be negative.");
        if (precision is { } min && maxPrecision is { } max && max < min)
            throw new ArgumentOutOfRangeException(nameof(maxPrecision), maxPrecision, "Max precision cannot be less than precision.");
    }

    private static string CurrencyPrefix(string currency) => currency switch
    {
        "USD" => "$",
        "EUR" => "\u20AC",
        "GBP" => "\u00A3",
        "JPY" => "\u00A5",
        "PHP" => "\u20B1",
        _ => $"{currency} ",
    };
}
