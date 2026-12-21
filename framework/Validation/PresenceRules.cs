using FluentValidation;
using Larasharp.Framework.Validation.Validators;

namespace Larasharp.Framework.Validation;

/// <summary>Laravel-style <c>filled</c>, <c>present*</c>, <c>missing*</c>, and conditional <c>required_*</c> validation rules.</summary>
public static class PresenceRules
{
    private const string PresentKey = "PresentValidator";
    private const string MissingKey = "MissingValidator";
    private const string RequiredKey = "NotEmptyValidator";

    /// <summary>Fails when the field is present (non-null or set <see cref="PatchField{T}"/>) yet empty.</summary>
    public static IRuleBuilderOptions<T, TProperty> Filled<T, TProperty>(this IRuleBuilder<T, TProperty> rule) =>
        Add(rule, "FilledValidator", static (_, value) => !PresenceState.IsPresent(value) || PresenceState.IsFilled(value));

    /// <summary>Fails when the field is absent (null or unset <see cref="PatchField{T}"/>).</summary>
    public static IRuleBuilderOptions<T, TProperty> Present<T, TProperty>(this IRuleBuilder<T, TProperty> rule) =>
        Add(rule, PresentKey, static (_, value) => PresenceState.IsPresent(value));

    /// <summary>Requires the field to be present when <paramref name="condition"/> returns true.</summary>
    public static IRuleBuilderOptions<T, TProperty> PresentIf<T, TProperty>(this IRuleBuilder<T, TProperty> rule, Func<T, bool> condition) =>
        AddWhen(rule, PresentKey, condition, expectPresent: true, requireFilled: false, invert: false);

    /// <summary>Requires the field to be present unless <paramref name="condition"/> returns true.</summary>
    public static IRuleBuilderOptions<T, TProperty> PresentUnless<T, TProperty>(this IRuleBuilder<T, TProperty> rule, Func<T, bool> condition) =>
        AddWhen(rule, PresentKey, condition, expectPresent: true, requireFilled: false, invert: true);

    /// <summary>Requires the field to be present when any of <paramref name="others"/> is filled.</summary>
    public static IRuleBuilderOptions<T, TProperty> PresentWith<T, TProperty>(this IRuleBuilder<T, TProperty> rule, params Func<T, object?>[] others) =>
        AddWhen(rule, PresentKey, Combine(others, requireAll: false, matchFilled: true), expectPresent: true, requireFilled: false, invert: false);

    /// <summary>Requires the field to be present when all of <paramref name="others"/> are filled.</summary>
    public static IRuleBuilderOptions<T, TProperty> PresentWithAll<T, TProperty>(this IRuleBuilder<T, TProperty> rule, params Func<T, object?>[] others) =>
        AddWhen(rule, PresentKey, Combine(others, requireAll: true, matchFilled: true), expectPresent: true, requireFilled: false, invert: false);

    /// <summary>Fails when the field is present (non-null or set <see cref="PatchField{T}"/>).</summary>
    public static IRuleBuilderOptions<T, TProperty> Missing<T, TProperty>(this IRuleBuilder<T, TProperty> rule) =>
        Add(rule, MissingKey, static (_, value) => !PresenceState.IsPresent(value));

    /// <summary>Requires the field to be missing when <paramref name="condition"/> returns true.</summary>
    public static IRuleBuilderOptions<T, TProperty> MissingIf<T, TProperty>(this IRuleBuilder<T, TProperty> rule, Func<T, bool> condition) =>
        AddWhen(rule, MissingKey, condition, expectPresent: false, requireFilled: false, invert: false);

    /// <summary>Requires the field to be missing unless <paramref name="condition"/> returns true.</summary>
    public static IRuleBuilderOptions<T, TProperty> MissingUnless<T, TProperty>(this IRuleBuilder<T, TProperty> rule, Func<T, bool> condition) =>
        AddWhen(rule, MissingKey, condition, expectPresent: false, requireFilled: false, invert: true);

    /// <summary>Requires the field to be missing when any of <paramref name="others"/> is filled.</summary>
    public static IRuleBuilderOptions<T, TProperty> MissingWith<T, TProperty>(this IRuleBuilder<T, TProperty> rule, params Func<T, object?>[] others) =>
        AddWhen(rule, MissingKey, Combine(others, requireAll: false, matchFilled: true), expectPresent: false, requireFilled: false, invert: false);

    /// <summary>Requires the field to be missing when all of <paramref name="others"/> are filled.</summary>
    public static IRuleBuilderOptions<T, TProperty> MissingWithAll<T, TProperty>(this IRuleBuilder<T, TProperty> rule, params Func<T, object?>[] others) =>
        AddWhen(rule, MissingKey, Combine(others, requireAll: true, matchFilled: true), expectPresent: false, requireFilled: false, invert: false);

    /// <summary>Requires the field to be present and non-empty when <paramref name="condition"/> returns true.</summary>
    public static IRuleBuilderOptions<T, TProperty> RequiredIf<T, TProperty>(this IRuleBuilder<T, TProperty> rule, Func<T, bool> condition) =>
        AddWhen(rule, RequiredKey, condition, expectPresent: true, requireFilled: true, invert: false);

    /// <summary>Requires the field to be present and non-empty unless <paramref name="condition"/> returns true.</summary>
    public static IRuleBuilderOptions<T, TProperty> RequiredUnless<T, TProperty>(this IRuleBuilder<T, TProperty> rule, Func<T, bool> condition) =>
        AddWhen(rule, RequiredKey, condition, expectPresent: true, requireFilled: true, invert: true);

    /// <summary>Requires the field to be filled when any of <paramref name="others"/> is filled.</summary>
    public static IRuleBuilderOptions<T, TProperty> RequiredWith<T, TProperty>(this IRuleBuilder<T, TProperty> rule, params Func<T, object?>[] others) =>
        AddWhen(rule, RequiredKey, Combine(others, requireAll: false, matchFilled: true), expectPresent: true, requireFilled: true, invert: false);

    /// <summary>Requires the field to be filled when all of <paramref name="others"/> are filled.</summary>
    public static IRuleBuilderOptions<T, TProperty> RequiredWithAll<T, TProperty>(this IRuleBuilder<T, TProperty> rule, params Func<T, object?>[] others) =>
        AddWhen(rule, RequiredKey, Combine(others, requireAll: true, matchFilled: true), expectPresent: true, requireFilled: true, invert: false);

    /// <summary>Requires the field to be filled when any of <paramref name="others"/> is missing or empty.</summary>
    public static IRuleBuilderOptions<T, TProperty> RequiredWithout<T, TProperty>(this IRuleBuilder<T, TProperty> rule, params Func<T, object?>[] others) =>
        AddWhen(rule, RequiredKey, Combine(others, requireAll: false, matchFilled: false), expectPresent: true, requireFilled: true, invert: false);

    /// <summary>Requires the field to be filled when all of <paramref name="others"/> are missing or empty.</summary>
    public static IRuleBuilderOptions<T, TProperty> RequiredWithoutAll<T, TProperty>(this IRuleBuilder<T, TProperty> rule, params Func<T, object?>[] others) =>
        AddWhen(rule, RequiredKey, Combine(others, requireAll: true, matchFilled: false), expectPresent: true, requireFilled: true, invert: false);

    /// <summary>Requires the field to be filled when <paramref name="other"/> is accepted.</summary>
    public static IRuleBuilderOptions<T, TProperty> RequiredIfAccepted<T, TProperty>(this IRuleBuilder<T, TProperty> rule, Func<T, object?> other) =>
        AddWhen(rule, RequiredKey, SelectorPredicate(other, PresenceState.IsAccepted), expectPresent: true, requireFilled: true, invert: false);

    /// <summary>Requires the field to be filled when <paramref name="other"/> is declined.</summary>
    public static IRuleBuilderOptions<T, TProperty> RequiredIfDeclined<T, TProperty>(this IRuleBuilder<T, TProperty> rule, Func<T, object?> other) =>
        AddWhen(rule, RequiredKey, SelectorPredicate(other, PresenceState.IsDeclined), expectPresent: true, requireFilled: true, invert: false);

    private static IRuleBuilderOptions<T, TProperty> AddWhen<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        string name,
        Func<T, bool> condition,
        bool expectPresent,
        bool requireFilled,
        bool invert)
    {
        ArgumentNullException.ThrowIfNull(condition);
        return Add(rule, name, (model, value) =>
        {
            var active = invert ? !condition(model) : condition(model);
            if (!active)
                return true;
            return requireFilled ? PresenceState.IsFilled(value)
                : expectPresent ? PresenceState.IsPresent(value)
                : !PresenceState.IsPresent(value);
        });
    }

    private static IRuleBuilderOptions<T, TProperty> Add<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        string name,
        Func<T, TProperty, bool> predicate) =>
        (rule ?? throw new ArgumentNullException(nameof(rule)))
            .SetValidator(new PresenceValidator<T, TProperty>(name, predicate));

    private static Func<T, bool> SelectorPredicate<T>(Func<T, object?> selector, Func<object?, bool> check)
    {
        ArgumentNullException.ThrowIfNull(selector);
        return model => check(selector(model));
    }

    private static Func<T, bool> Combine<T>(Func<T, object?>[] others, bool requireAll, bool matchFilled)
    {
        ArgumentNullException.ThrowIfNull(others);
        if (others.Length == 0 || others.Any(static selector => selector is null))
        {
            throw new ArgumentException("At least one non-null field selector must be provided.", nameof(others));
        }

        return model => requireAll
            ? others.All(selector => PresenceState.IsFilled(selector(model)) == matchFilled)
            : others.Any(selector => PresenceState.IsFilled(selector(model)) == matchFilled);
    }
}
