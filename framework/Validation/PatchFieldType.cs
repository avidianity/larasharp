namespace Larasharp.Framework.Validation;

/// <summary>Helpers for <see cref="PatchField{T}"/>.</summary>
internal static class PatchFieldType
{
    /// <summary>True when the type is an <see cref="PatchField{T}"/>.</summary>
    public static bool IsPatchField(Type? type) => type is { IsGenericType: true } && type.GetGenericTypeDefinition() == typeof(PatchField<>);

    /// <summary>Returns the wrapped type of an <see cref="PatchField{T}"/>, or null for any other type.</summary>
    public static Type? ValueType(Type type) => IsPatchField(type) ? type.GetGenericArguments()[0] : null;
}
