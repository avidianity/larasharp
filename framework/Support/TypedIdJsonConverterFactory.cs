using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Larasharp.Framework.Support;

/// <summary>AOT-safe <see cref="JsonConverterFactory"/> that serializes <see cref="UlidId{T}"/>, <see cref="EntityId{T}"/>, and <see cref="LegacyId{T}"/> as plain scalar values and dictionary keys.</summary>
public sealed class TypedIdJsonConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert)
    {
        if (typeToConvert is null || !typeToConvert.IsGenericType)
            return false;
        var def = typeToConvert.GetGenericTypeDefinition();
        return def == typeof(UlidId<>) || def == typeof(EntityId<>) || def == typeof(LegacyId<>);
    }

    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2059:Unrecognized value passed to the parameter of method 'RuntimeHelpers.RunClassConstructor'",
        Justification = "CanConvert restricts typeToConvert to closed UlidId<T>, EntityId<T>, and LegacyId<T> types whose static constructors register their closed JsonConverter<T> instances.")]
    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(typeToConvert);
        RuntimeHelpers.RunClassConstructor(typeToConvert.TypeHandle);
        return TypedIdJsonRegistry.Get(typeToConvert);
    }
}
