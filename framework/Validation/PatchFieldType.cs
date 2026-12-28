using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Larasharp.Framework.Validation;

/// <summary>Helpers for <see cref="PatchField{T}"/>.</summary>
public static class PatchFieldType
{
    private static readonly ConcurrentDictionary<Type, (PropertyInfo IsSet, PropertyInfo Value)> Accessors = new();

    /// <summary>True when the type is an <see cref="PatchField{T}"/>.</summary>
    public static bool IsPatchField(Type? type) => type is { IsGenericType: true } && type.GetGenericTypeDefinition() == typeof(PatchField<>);

    /// <summary>Returns the wrapped type of an <see cref="PatchField{T}"/>, or null for any other type.</summary>
    internal static Type? ValueType(Type type) => IsPatchField(type) ? type.GetGenericArguments()[0] : null;

    /// <summary>Unwraps a boxed <see cref="PatchField{T}"/> value into its <c>IsSet</c> flag and inner value.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2075:Target parameter argument does not satisfy DynamicallyAccessedMembersAttribute", Justification = "PatchField<T> always retains its IsSet and Value public properties.")]
    internal static bool TryUnwrap(object? candidate, out bool isSet, out object? value)
    {
        if (candidate is null || !IsPatchField(candidate.GetType()))
        {
            isSet = false;
            value = null;
            return false;
        }

        var (isSetProp, valueProp) = Accessors.GetOrAdd(candidate.GetType(), static type => (
            type.GetProperty(nameof(PatchField<object>.IsSet))!,
            type.GetProperty(nameof(PatchField<object>.Value))!));
        isSet = (bool)isSetProp.GetValue(candidate)!;
        value = isSet ? valueProp.GetValue(candidate) : null;
        return true;
    }
}
