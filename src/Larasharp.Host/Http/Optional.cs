using System.Text.Json;
using System.Text.Json.Serialization;

namespace Larasharp.Host.Http;

/// <summary>
/// A <c>PATCH</c> field that tells an absent field from one sent as <c>null</c>.
/// An absent field is left unchanged, a <c>null</c> field is cleared, and any other value replaces it.
/// </summary>
[JsonConverter(typeof(OptionalConverterFactory))]
internal readonly record struct Optional<T>
{
    public Optional(T? value)
    {
        Value = value;
        IsSet = true;
    }

    /// <summary>True when the request carried the field, even as <c>null</c>.</summary>
    public bool IsSet { get; }

    /// <summary>The sent value, which is <c>null</c> when the client cleared the field.</summary>
    public T? Value { get; }
}

/// <summary>Helpers for <see cref="Optional{T}"/>.</summary>
internal static class Optional
{
    /// <summary>True when the type is an <see cref="Optional{T}"/>.</summary>
    public static bool IsOptional(Type? type) => type is { IsGenericType: true } && type.GetGenericTypeDefinition() == typeof(Optional<>);

    /// <summary>Returns the wrapped type of an <see cref="Optional{T}"/>, or null for any other type.</summary>
    public static Type? ValueType(Type type) => IsOptional(type) ? type.GetGenericArguments()[0] : null;
}

/// <summary>Reads and writes <see cref="Optional{T}"/> as its plain value.</summary>
internal sealed class OptionalConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) => Optional.IsOptional(typeToConvert);

    public override JsonConverter? CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        (JsonConverter?)Activator.CreateInstance(typeof(OptionalConverter<>).MakeGenericType(typeToConvert.GetGenericArguments()[0]));

    private sealed class OptionalConverter<T> : JsonConverter<Optional<T>>
    {
        public override bool HandleNull => true;

        public override Optional<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            new(((JsonConverter<T>)options.GetConverter(typeof(T))).Read(ref reader, typeof(T), options));

        public override void Write(Utf8JsonWriter writer, Optional<T> value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value.Value, options);
    }
}
