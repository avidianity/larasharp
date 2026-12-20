using System.Text.Json;
using System.Text.Json.Serialization;

namespace Larasharp.Framework.Validation;

/// <summary>Reads and writes <see cref="PatchField{T}"/> as its plain value.</summary>
internal sealed class PatchFieldConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) => PatchFieldType.IsPatchField(typeToConvert);

    public override JsonConverter? CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        (JsonConverter?)Activator.CreateInstance(typeof(PatchFieldConverter<>).MakeGenericType(typeToConvert.GetGenericArguments()[0]));

    private sealed class PatchFieldConverter<T> : JsonConverter<PatchField<T>>
    {
        public override bool HandleNull => true;

        public override PatchField<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null)
            {
                if (options.GetConverter(typeof(T)) is JsonConverter<T> { HandleNull: true } nullHandler)
                {
                    return new(nullHandler.Read(ref reader, typeof(T), options));
                }

                return default(T) is null
                    ? new PatchField<T>(default)
                    : throw new JsonException($"The JSON value could not be converted to {typeof(T)}.");
            }

            if (options.GetConverter(typeof(T)) is JsonConverter<T> converter)
            {
                return new(converter.Read(ref reader, typeof(T), options));
            }

            try
            {
                return new(JsonSerializer.Deserialize<T>(ref reader, options));
            }
            catch (JsonException error) when (error.Path is null or "$")
            {
                throw new JsonException(error.Message, error);
            }
        }

        public override void Write(Utf8JsonWriter writer, PatchField<T> value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value.Value, options);
    }
}
