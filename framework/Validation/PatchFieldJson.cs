using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Larasharp.Framework.Validation;

/// <summary>Configures <see cref="JsonSerializerOptions"/> so unset <see cref="PatchField{T}"/> properties are omitted on serialization.</summary>
public static class PatchFieldJson
{
    private static readonly ConcurrentDictionary<Type, PropertyInfo> IsSetProperties = new();

    /// <summary>Adds the <see cref="PatchField{T}"/> serialization modifier to <paramref name="options"/>.</summary>
    public static JsonSerializerOptions Configure(JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var resolver = options.TypeInfoResolver ?? new DefaultJsonTypeInfoResolver();
        options.TypeInfoResolver = resolver.WithAddedModifier(OmitUnset);
        return options;
    }

    /// <summary>Marks <see cref="PatchField{T}"/> object properties so unset instances are skipped during serialization.</summary>
    public static void OmitUnset(JsonTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        if (typeInfo.Kind != JsonTypeInfoKind.Object)
        {
            return;
        }

        foreach (var property in typeInfo.Properties)
        {
            if (!PatchFieldType.IsPatchField(property.PropertyType))
            {
                continue;
            }

            var isSet = IsSetProperties.GetOrAdd(property.PropertyType, static type => type.GetProperty(nameof(PatchField<object>.IsSet))!);
            var existing = property.ShouldSerialize;
            property.ShouldSerialize = (parent, value) =>
                value is not null
                && (bool)isSet.GetValue(value)!
                && (existing is null || existing(parent, value));
        }
    }
}
