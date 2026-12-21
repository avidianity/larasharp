using System.Text.Json.Serialization;

namespace Larasharp.Framework.Validation;

/// <summary>
/// A <c>PATCH</c> field that tells an absent field from one sent as <c>null</c>.
/// An absent field is left unchanged, a <c>null</c> field is cleared, and any other value replaces it.
/// </summary>
[JsonConverter(typeof(PatchFieldConverterFactory))]
public readonly record struct PatchField<T>
{
    public PatchField(T? value)
    {
        Value = value;
        IsSet = true;
    }

    /// <summary>True when the request carried the field, even as <c>null</c>.</summary>
    public bool IsSet { get; }

    /// <summary>The sent value, which is <c>null</c> when the client cleared the field.</summary>
    public T? Value { get; }

    /// <summary>Returns <see cref="Value"/> when <see cref="IsSet"/> is true, or <paramref name="fallback"/> when unset.</summary>
    public T? GetValueOrDefault(T? fallback = default) => IsSet ? Value : fallback;

    /// <summary>Transforms the carried value when <see cref="IsSet"/> is true; preserves unset state otherwise.</summary>
    public PatchField<TResult> Map<TResult>(Func<T?, TResult?> map)
    {
        ArgumentNullException.ThrowIfNull(map);
        return IsSet ? new(map(Value)) : default;
    }

    /// <summary>Invokes <paramref name="apply"/> with <see cref="Value"/> only when <see cref="IsSet"/> is true.</summary>
    public void Apply(Action<T?> apply)
    {
        ArgumentNullException.ThrowIfNull(apply);
        if (IsSet)
        {
            apply(Value);
        }
    }
}
