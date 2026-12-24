using Larasharp.Framework.Support.Contracts;
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Larasharp.Framework.Support;

[SuppressMessage("Design", "CA1000:Do not declare static members on generic types", Justification = "Implements IParsable<T> for route and query binding and provides strongly-typed UUID v7 construction.")]
[JsonConverter(typeof(TypedIdJsonConverterFactory))]
public sealed record EntityId<T> : TypedId<EntityId<T>, Guid>, IParsable<EntityId<T>>, ITypedIdJson<EntityId<T>>, ITypedIdJsonValue
{
    public EntityId(Guid value)
        : base(Validate(value))
    {
    }

    public DateTimeOffset Timestamp
    {
        get
        {
            Span<byte> bytes = stackalloc byte[16];
            Value.TryWriteBytes(bytes, bigEndian: true, out _);
            long unixMilliseconds = ((long)BinaryPrimitives.ReadUInt32BigEndian(bytes[..4]) << 16)
                | BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(4, 2));
            return DateTimeOffset.FromUnixTimeMilliseconds(unixMilliseconds);
        }
    }

    public static EntityId<T> New(DateTimeOffset? timestamp = null) =>
        new(timestamp is { } instant ? Guid.CreateVersion7(instant) : Guid.CreateVersion7());

    public static EntityId<T> Parse(string s, IFormatProvider? provider = null)
    {
        ArgumentNullException.ThrowIfNull(s);
        return TryParse(s, provider, out var result)
            ? result
            : throw new FormatException($"Value '{s}' is not a valid UUID v7.");
    }

    public static bool TryParse(
        [NotNullWhen(true)] string? s,
        IFormatProvider? provider,
        [MaybeNullWhen(false)] out EntityId<T> result)
    {
        if (Guid.TryParse(s, provider ?? CultureInfo.InvariantCulture, out var guid) && IsUuidV7(guid))
        {
            result = new EntityId<T>(guid);
            return true;
        }

        result = null;
        return false;
    }

    public override string ToString() => Value.ToString("D");

    static EntityId<T> ITypedIdJson<EntityId<T>>.ReadJson(ref Utf8JsonReader reader) =>
        reader.TokenType == JsonTokenType.String && TryParse(reader.GetString(), CultureInfo.InvariantCulture, out var id)
            ? id
            : throw new JsonException();

    static EntityId<T> ITypedIdJson<EntityId<T>>.ReadJsonPropertyName(ref Utf8JsonReader reader) =>
        TryParse(reader.GetString(), CultureInfo.InvariantCulture, out var id)
            ? id
            : throw new JsonException();

    void ITypedIdJson<EntityId<T>>.WriteJson(Utf8JsonWriter writer) => writer.WriteStringValue(Value.ToString("D"));

    void ITypedIdJsonValue.WriteJsonValue(Utf8JsonWriter writer) => writer.WriteStringValue(Value.ToString("D"));

    void ITypedIdJson<EntityId<T>>.WriteJsonPropertyName(Utf8JsonWriter writer) => writer.WritePropertyName(Value.ToString("D"));

    private static Guid Validate(Guid value) =>
        IsUuidV7(value) ? value : throw new ArgumentException("Expected a UUID v7.", nameof(value));

    private static bool IsUuidV7(Guid value) =>
        value.Version == 7 && value.Variant is >= 8 and <= 11;
}
