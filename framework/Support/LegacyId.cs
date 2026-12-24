using Larasharp.Framework.Support.Contracts;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Larasharp.Framework.Support;

[SuppressMessage("Design", "CA1000:Do not declare static members on generic types", Justification = "Implements IParsable<T> for route and query binding.")]
[JsonConverter(typeof(TypedIdJsonConverterFactory))]
public sealed record LegacyId<T>(int Value) : TypedId<LegacyId<T>, int>(Value), IParsable<LegacyId<T>>, ITypedIdJson<LegacyId<T>>, ITypedIdJsonValue
{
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

    static LegacyId<T> ITypedIdJson<LegacyId<T>>.ReadJson(ref Utf8JsonReader reader) =>
        reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var number)
            ? new LegacyId<T>(number)
            : throw new JsonException();

    static LegacyId<T> ITypedIdJson<LegacyId<T>>.ReadJsonPropertyName(ref Utf8JsonReader reader) =>
        TryParse(reader.GetString(), CultureInfo.InvariantCulture, out var id)
            ? id
            : throw new JsonException();

    void ITypedIdJson<LegacyId<T>>.WriteJson(Utf8JsonWriter writer) => writer.WriteNumberValue(Value);

    void ITypedIdJsonValue.WriteJsonValue(Utf8JsonWriter writer) => writer.WriteNumberValue(Value);

    void ITypedIdJson<LegacyId<T>>.WriteJsonPropertyName(Utf8JsonWriter writer) => writer.WritePropertyName(Value.ToString(CultureInfo.InvariantCulture));
}
