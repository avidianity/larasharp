using Larasharp.Framework.Support.Contracts;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Larasharp.Framework.Support;

/// <summary>AOT-safe <see cref="JsonConverterFactory"/> that serializes <see cref="UlidId{T}"/>, <see cref="EntityId{T}"/>, and <see cref="LegacyId{T}"/> as plain scalar values and dictionary keys.</summary>
public sealed class TypedIdJsonConverterFactory : JsonConverterFactory
{
    private static readonly JsonConverter RootedCanonical = new Converter<UlidId<object>>();

    public override bool CanConvert(Type typeToConvert)
    {
        if (typeToConvert is null || !typeToConvert.IsGenericType)
            return false;
        var def = typeToConvert.GetGenericTypeDefinition();
        return def == typeof(UlidId<>) || def == typeof(EntityId<>) || def == typeof(LegacyId<>);
    }

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(typeToConvert);
        _ = RootedCanonical;
        return CreateClosedConverter(typeToConvert);
    }

    [UnconditionalSuppressMessage(
        "AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "Converter<TSelf> is constrained to reference types (TSelf : class) and rooted via Converter<UlidId<object>>, so Native AOT shares its canonical implementation for all closed typed IDs.")]
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2070:'this' argument does not satisfy 'DynamicallyAccessedMembersAttribute' in call to target method.",
        Justification = "Converter<TSelf> is a private nested class whose public parameterless constructor is preserved via Converter<UlidId<object>>.")]
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2072:Target parameter argument does not satisfy 'DynamicallyAccessedMembersAttribute' in call to target method.",
        Justification = "Converter<TSelf> has a public parameterless constructor preserved via Converter<UlidId<object>>.")]
    private static JsonConverter CreateClosedConverter(Type typeToConvert) =>
        (JsonConverter)Activator.CreateInstance(typeof(Converter<>).MakeGenericType(typeToConvert))!;

    private sealed class Converter<TSelf> : JsonConverter<TSelf>
        where TSelf : class, ITypedIdJson<TSelf>
    {
        public override TSelf Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String && options.NumberHandling.HasFlag(JsonNumberHandling.AllowReadingFromString)
                ? TSelf.ReadJsonPropertyName(ref reader)
                : TSelf.ReadJson(ref reader);

        public override void Write(Utf8JsonWriter writer, TSelf value, JsonSerializerOptions options)
        {
            ArgumentNullException.ThrowIfNull(writer);
            ArgumentNullException.ThrowIfNull(value);
            value.WriteJson(writer);
        }

        public override TSelf ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            TSelf.ReadJsonPropertyName(ref reader);

        public override void WriteAsPropertyName(Utf8JsonWriter writer, TSelf value, JsonSerializerOptions options)
        {
            ArgumentNullException.ThrowIfNull(writer);
            ArgumentNullException.ThrowIfNull(value);
            value.WriteJsonPropertyName(writer);
        }
    }
}
