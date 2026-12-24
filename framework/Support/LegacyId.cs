using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json.Serialization;

namespace Larasharp.Framework.Support;

[SuppressMessage("Design", "CA1000:Do not declare static members on generic types", Justification = "Implements IParsable<T> for route and query binding.")]
[JsonConverter(typeof(TypedIdJsonConverterFactory))]
public sealed record LegacyId<T>(int Value) : TypedId<LegacyId<T>, int>(Value), IParsable<LegacyId<T>>
{
    static LegacyId() => TypedIdJsonRegistry.Register(
        TypedIdJsonRegistry.ValueKind.Int32,
        static raw => new LegacyId<T>((int)raw),
        static id => id.Value);

    public static LegacyId<T> Parse(string s, IFormatProvider? provider = null)
    {
        ArgumentNullException.ThrowIfNull(s);
        return int.TryParse(s, NumberStyles.Integer, provider ?? CultureInfo.InvariantCulture, out var parsed)
            ? new LegacyId<T>(parsed)
            : throw new FormatException($"Value '{s}' is not a valid legacy identifier.");
    }

    public static bool TryParse(
        [NotNullWhen(true)] string? s,
        IFormatProvider? provider,
        [MaybeNullWhen(false)] out LegacyId<T> result)
    {
        var parsed = int.TryParse(s, NumberStyles.Integer, provider ?? CultureInfo.InvariantCulture, out var value);
        result = parsed ? new LegacyId<T>(value) : null;
        return parsed;
    }

    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
}
