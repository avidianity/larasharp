using Larasharp.Framework.Support.Contracts;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Larasharp.Framework.Support;

[SuppressMessage("Design", "CA1000:Do not declare static members on generic types", Justification = "Implements IParsable<T> for route and query binding and provides strongly-typed ULID construction.")]
[JsonConverter(typeof(TypedIdJsonConverterFactory))]
public sealed record UlidId<T>(Ulid Value) : TypedId<UlidId<T>, Ulid>(Value), IParsable<UlidId<T>>, ITypedIdJson<UlidId<T>>, ITypedIdJsonValue
{
    /// <summary>
    /// The UTC millisecond timestamp encoded in <see cref="TypedId{TSelf, TValue}.Value"/>.
    /// Throws <see cref="ArgumentOutOfRangeException"/> when the encoded 48-bit millisecond timestamp exceeds <see cref="DateTimeOffset.MaxValue"/> (year 9999).
    /// </summary>
    public DateTimeOffset Timestamp => Value.Timestamp;

    public static UlidId<T> New(DateTimeOffset? timestamp = null) => new(Ulid.New(timestamp));

    public static UlidId<T> Parse(string s, IFormatProvider? provider = null) =>
        new(Ulid.Parse(s, provider));

    public static bool TryParse(
        [NotNullWhen(true)] string? s,
        IFormatProvider? provider,
        [MaybeNullWhen(false)] out UlidId<T> result)
    {
        var parsed = Ulid.TryParse(s, provider, out var ulid);
        result = parsed ? new UlidId<T>(ulid) : null;
        return parsed;
    }

    public override string ToString() => Value.ToString();

    static UlidId<T> ITypedIdJson<UlidId<T>>.ReadJson(ref Utf8JsonReader reader) =>
        reader.TokenType == JsonTokenType.String && Ulid.TryParse(reader.GetString(), out var ulid)
            ? new UlidId<T>(ulid)
            : throw new JsonException();

    static UlidId<T> ITypedIdJson<UlidId<T>>.ReadJsonPropertyName(ref Utf8JsonReader reader) =>
        Ulid.TryParse(reader.GetString(), out var ulid)
            ? new UlidId<T>(ulid)
            : throw new JsonException();

    void ITypedIdJson<UlidId<T>>.WriteJson(Utf8JsonWriter writer) => WriteUlidJson(writer);

    void ITypedIdJsonValue.WriteJsonValue(Utf8JsonWriter writer) => WriteUlidJson(writer);

    private void WriteUlidJson(Utf8JsonWriter writer)
    {
        Span<byte> utf8 = stackalloc byte[UlidCodec.Length];
        Value.TryFormat(utf8, out _, default, CultureInfo.InvariantCulture);
        writer.WriteStringValue(utf8);
    }

    void ITypedIdJson<UlidId<T>>.WriteJsonPropertyName(Utf8JsonWriter writer)
    {
        Span<byte> utf8 = stackalloc byte[UlidCodec.Length];
        Value.TryFormat(utf8, out _, default, CultureInfo.InvariantCulture);
        writer.WritePropertyName(utf8);
    }
}
