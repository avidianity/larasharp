using Larasharp.Framework.Support;
using System.Globalization;

namespace Larasharp.Framework.Database;

/// <summary>Converts a floating-point value to the shortest decimal that identifies it, so that the stored 1.1 is read as 1.1.</summary>
public static class DecimalConversion
{
    /// <summary>Converts a database number to a decimal.</summary>
    public static decimal ToDecimal(object value) => value switch
    {
        double number => Number.ToDecimal(number),
        float number => Number.ToDecimal(number),
        _ => Convert.ToDecimal(value, CultureInfo.InvariantCulture),
    };
}
