using System.Text.Json;
using System.Text.Json.Serialization;

namespace Larasharp.Framework.Validation;

/// <summary>Reads and writes <see cref="PatchField{T}"/> as its plain value.</summary>
internal sealed class PatchFieldConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) => OptionalType.IsOptional(typeToConvert);

    public override JsonConverter? CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        (JsonConverter?)Activator.CreateInstance((typeToConvert.GetGenericTypeDefinition() == typeof(Optional<>) ? typeof(LegacyConverter<>) : typeof(PatchFieldConverter<>)).MakeGenericType(typeToConvert.GetGenericArguments()[0]));

    private sealed class LegacyConverter<T> : JsonConverter<Optional<T>>
    {
        public override bool HandleNull => true;

        public override Optional<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            new(new PatchFieldConverter<T>().Read(ref reader, typeof(PatchField<T>), options).Value);

        public override void Write(Utf8JsonWriter writer, Optional<T> value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value.Value, options);
    }

    private sealed class PatchFieldConverter<T> : JsonConverter<PatchField<T>>
    {
        public override bool HandleNull => true;

        public override PatchField<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            new(((JsonConverter<T>)options.GetConverter(typeof(T))).Read(ref reader, typeof(T), options));

        public override void Write(Utf8JsonWriter writer, PatchField<T> value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value.Value, options);
    }
}
