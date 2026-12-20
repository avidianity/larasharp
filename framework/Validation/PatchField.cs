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
}
