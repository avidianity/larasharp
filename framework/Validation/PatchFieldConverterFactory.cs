using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Larasharp.Framework.Validation;

/// <summary>Reads and writes <see cref="PatchField{T}"/> as its plain value.</summary>
internal sealed class PatchFieldConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) => PatchFieldType.IsPatchField(typeToConvert);

    public override JsonConverter? CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        var valueType = typeToConvert.GetGenericArguments()[0];
        return RuntimeFeature.IsDynamicCodeSupported
            ? CreateGenericConverter(valueType)
            : CreateAotConverter(typeToConvert, valueType);
    }

    internal static JsonConverter CreateAotConverter(Type patchType, Type valueType) =>
        new AotPatchFieldConverter(patchType, valueType);

    [UnconditionalSuppressMessage("AOT", "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.", Justification = "Only called when RuntimeFeature.IsDynamicCodeSupported is true; AOT uses AotPatchFieldConverter.")]
    [UnconditionalSuppressMessage("Trimming", "IL2055:Either the type on which the MakeGenericType is called can't be statically determined, or the type parameters to be used for generic arguments can't be statically determined.", Justification = "Only called when RuntimeFeature.IsDynamicCodeSupported is true; AOT uses AotPatchFieldConverter.")]
    [UnconditionalSuppressMessage("Trimming", "IL2072:Target parameter argument does not satisfy 'DynamicallyAccessedMembersAttribute' in call to target method.", Justification = "PatchFieldConverter<T> has an accessible parameterless constructor.")]
    private static JsonConverter? CreateGenericConverter(Type valueType) =>
        (JsonConverter?)Activator.CreateInstance(typeof(PatchFieldConverter<>).MakeGenericType(valueType));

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

    /// <summary>AOT-safe converter that avoids runtime <see cref="Type.MakeGenericType"/> for value-type <see cref="PatchField{T}"/>.</summary>
    private sealed class AotPatchFieldConverter : JsonConverter<object?>
    {
        private readonly Type patchType;
        private readonly Type valueType;
        private readonly ConstructorInfo constructor;

        [UnconditionalSuppressMessage("Trimming", "IL2070:Target parameter argument does not satisfy 'DynamicallyAccessedMembersAttribute' in call to target method.", Justification = "PatchField<T>(T?) is a public constructor on the already-instantiated PatchField<T> type.")]
        public AotPatchFieldConverter(Type patchType, Type valueType)
        {
            this.patchType = patchType;
            this.valueType = valueType;
            constructor = patchType.GetConstructor([valueType])!;
        }

        public override bool HandleNull => true;

        public override bool CanConvert(Type typeToConvert) => typeToConvert == patchType;

        public override object? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var valueInfo = options.GetTypeInfo(valueType);
            try
            {
                var inner = JsonSerializer.Deserialize(ref reader, valueInfo);
                return constructor.Invoke([inner]);
            }
            catch (JsonException error)
            {
                throw new JsonException(error.Message, error);
            }
        }

        public override void Write(Utf8JsonWriter writer, object? value, JsonSerializerOptions options)
        {
            PatchFieldType.TryUnwrap(value, out _, out var inner);
            JsonSerializer.Serialize(writer, inner, options.GetTypeInfo(valueType));
        }
    }
}
