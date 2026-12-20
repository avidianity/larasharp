
namespace Larasharp.Framework.Validation;

/// <summary>Helpers for <see cref="Optional{T}"/>.</summary>
internal static class OptionalType
{
    /// <summary>True when the type is an <see cref="Optional{T}"/>.</summary>
    public static bool IsOptional(Type? type) => type is { IsGenericType: true } && (type.GetGenericTypeDefinition() == typeof(Optional<>) || type.GetGenericTypeDefinition() == typeof(PatchField<>));

    /// <summary>Returns the wrapped type of an <see cref="Optional{T}"/>, or null for any other type.</summary>
    public static Type? ValueType(Type type) => IsOptional(type) ? type.GetGenericArguments()[0] : null;
}
