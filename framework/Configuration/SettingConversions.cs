using System.Globalization;

namespace Larasharp.Framework.Configuration;

/// <summary>Converts present values. Each reader owns its defaults and diagnostics.</summary>
internal static class SettingConversions
{
    internal static bool TryInteger(string text, out int value) =>
        int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);

    internal static bool TryFloat(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    internal static bool TryBoolean(string text, out bool value) => bool.TryParse(text, out value);

    internal static bool TryEnum<TEnum>(string text, out TEnum value) where TEnum : struct, Enum =>
        Enum.TryParse(text, ignoreCase: true, out value) && text.Equals(Enum.GetName(value), StringComparison.OrdinalIgnoreCase);

    internal static string[] List(string text, bool keepEmpty = false) =>
        text.Split(',', StringSplitOptions.TrimEntries | (keepEmpty ? StringSplitOptions.None : StringSplitOptions.RemoveEmptyEntries));
}
