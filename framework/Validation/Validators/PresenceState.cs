using Larasharp.Framework.Support;
using System.Collections;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Laravel-style presence, emptiness, acceptance, and declination classifiers.</summary>
internal static class PresenceState
{
    private static readonly HashSet<string> AcceptedTokens = new(["yes", "on", "true", "1"], StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> DeclinedTokens = new(["no", "off", "false", "0"], StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> BooleanTokens = new(["true", "false", "1", "0"], StringComparer.OrdinalIgnoreCase);

    public static bool IsPresent(object? value) =>
        value is not null && (!PatchFieldType.IsPatchField(value.GetType()) || ReadPatchSet(value));

    public static bool IsFilled(object? value)
    {
        if (value is null)
            return false;
        if (PatchFieldType.IsPatchField(value.GetType()))
            return ReadPatchSet(value) && IsFilled(ReadPatchValue(value));
        if (value is string text)
            return !string.IsNullOrWhiteSpace(text);
        if (value is Guid id)
            return id != Guid.Empty;
        if (value is Ulid ulid)
            return ulid != Ulid.Empty;
        if (value is IEnumerable items)
            return HasAnyElement(items);
        return true;
    }

    public static bool IsAccepted(object? value) => Unwrap(value) switch
    {
        true or 1 or 1L => true,
        string text => AcceptedTokens.Contains(text),
        _ => false,
    };

    public static bool IsDeclined(object? value) => Unwrap(value) switch
    {
        false or 0 or 0L => true,
        string text => DeclinedTokens.Contains(text),
        _ => false,
    };

    public static bool IsBooleanLike(object? value, bool strict) => Unwrap(value) switch
    {
        bool => true,
        _ when strict => false,
        0 or 1 or 0L or 1L => true,
        string text => BooleanTokens.Contains(text),
        _ => false,
    };

    private static bool HasAnyElement(IEnumerable items)
    {
        foreach (var _ in items)
            return true;
        return false;
    }

    private static object? Unwrap(object? value) =>
        value is null ? null
        : PatchFieldType.IsPatchField(value.GetType())
            ? (ReadPatchSet(value) ? ReadPatchValue(value) : null)
            : value;

    private static bool ReadPatchSet(object value) =>
        (bool)value.GetType().GetProperty(nameof(PatchField<object>.IsSet))!.GetValue(value)!;

    private static object? ReadPatchValue(object value) =>
        value.GetType().GetProperty(nameof(PatchField<object>.Value))!.GetValue(value);
}
