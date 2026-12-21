namespace Larasharp.Framework.Validation;

/// <summary>Factory helpers for constructing <see cref="PatchField{T}"/> values without repeating generic type arguments.</summary>
public static class PatchFields
{
    /// <summary>Creates a set <see cref="PatchField{T}"/> carrying <paramref name="value"/>.</summary>
    public static PatchField<T> Set<T>(T? value) => new(value);

    /// <summary>Returns an unset <see cref="PatchField{T}"/> representing field omission.</summary>
    public static PatchField<T> Unset<T>() => default;
}
