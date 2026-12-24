using System.Globalization;

namespace Larasharp.Framework.Database;

/// <summary>Converts a floating-point value to the shortest decimal that identifies it, so that the stored 1.1 is read as 1.1.</summary>
internal static class DecimalConversion
{
    internal static decimal ToDecimal(object value) => value switch
    {
        double number when double.IsFinite(number) => Parse(number.ToString("R", CultureInfo.InvariantCulture)),
        float number when float.IsFinite(number) => Parse(number.ToString("R", CultureInfo.InvariantCulture)),
        _ => Convert.ToDecimal(value, CultureInfo.InvariantCulture),
    };

    private static decimal Parse(string text) => decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
}
