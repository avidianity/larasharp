using FluentValidation;
using Larasharp.Framework.Validation.Validators;
using System.Linq.Expressions;

namespace Larasharp.Framework.Validation;

/// <summary>Laravel-style membership, acceptance, comparison, prohibition, bail, existence, and uniqueness rules.</summary>
public static class ValueRules
{
    /// <summary>Stops running remaining rules on this property after its first validation failure (Laravel <c>bail</c>).</summary>
    public static IRuleBuilderInitial<T, TProperty> Bail<T, TProperty>(this IRuleBuilderInitial<T, TProperty> rule) =>
        (rule ?? throw new ArgumentNullException(nameof(rule))).Cascade(CascadeMode.Stop);

    /// <summary>Fails when the value is not contained in <paramref name="allowed"/>.</summary>
    public static IRuleBuilderOptions<T, TProperty> In<T, TProperty>(this IRuleBuilder<T, TProperty> rule, params TProperty[] allowed) =>
        rule.In(allowed, null);

    /// <summary>Fails when the value is not contained in <paramref name="allowed"/>.</summary>
    public static IRuleBuilderOptions<T, TProperty> In<T, TProperty>(
        this IRuleBuilder<T, TProperty> rule,
        IEnumerable<TProperty> allowed,
        IEqualityComparer<TProperty>? comparer) =>
        Set(rule, new AllowedValuesValidator<T, TProperty>(allowed, comparer));

    /// <summary>Fails when the value is contained in <paramref name="disallowed"/>.</summary>
    public static IRuleBuilderOptions<T, TProperty> NotIn<T, TProperty>(this IRuleBuilder<T, TProperty> rule, params TProperty[] disallowed) =>
        rule.NotIn(disallowed, null);

    /// <summary>Fails when the value is contained in <paramref name="disallowed"/>.</summary>
    public static IRuleBuilderOptions<T, TProperty> NotIn<T, TProperty>(
        this IRuleBuilder<T, TProperty> rule,
        IEnumerable<TProperty> disallowed,
        IEqualityComparer<TProperty>? comparer) =>
        Set(rule, new DisallowedValuesValidator<T, TProperty>(disallowed, comparer));

    /// <summary>Fails when a non-null value does not exist in another collection on the request (Laravel <c>in_array</c>).</summary>
    public static IRuleBuilderOptions<T, TProperty> InCollection<T, TProperty>(
        this IRuleBuilder<T, TProperty> rule,
        Func<T, IEnumerable<TProperty>?> source,
        IEqualityComparer<TProperty>? comparer = null) =>
        Set(rule, new InCollectionValidator<T, TProperty>(source ?? throw new ArgumentNullException(nameof(source)), comparer));

    /// <summary>Fails when the field is not accepted (<c>true</c>, <c>1</c>, <c>"1"</c>, <c>"yes"</c>, <c>"on"</c>, or <c>"true"</c>).</summary>
    public static IRuleBuilderOptions<T, TProperty> Accepted<T, TProperty>(this IRuleBuilder<T, TProperty> rule) =>
        Set(rule, new AcceptanceValidator<T, TProperty>("AcceptedValidator", PresenceState.IsAccepted, skipNull: false));

    /// <summary>Requires the field to be accepted when <paramref name="condition"/> returns true.</summary>
    public static IRuleBuilderOptions<T, TProperty> AcceptedIf<T, TProperty>(this IRuleBuilder<T, TProperty> rule, Func<T, bool> condition) =>
        AddGuarded(rule, "AcceptedValidator", condition, PresenceState.IsAccepted);

    /// <summary>Fails when the field is not declined (<c>false</c>, <c>0</c>, <c>"0"</c>, <c>"no"</c>, <c>"off"</c>, or <c>"false"</c>).</summary>
    public static IRuleBuilderOptions<T, TProperty> Declined<T, TProperty>(this IRuleBuilder<T, TProperty> rule) =>
        Set(rule, new AcceptanceValidator<T, TProperty>("DeclinedValidator", PresenceState.IsDeclined, skipNull: false));

    /// <summary>Requires the field to be declined when <paramref name="condition"/> returns true.</summary>
    public static IRuleBuilderOptions<T, TProperty> DeclinedIf<T, TProperty>(this IRuleBuilder<T, TProperty> rule, Func<T, bool> condition) =>
        AddGuarded(rule, "DeclinedValidator", condition, PresenceState.IsDeclined);

    /// <summary>Fails when a non-null value cannot be represented as a boolean (restricts to native <see cref="bool"/> when <paramref name="strict"/> is true).</summary>
    public static IRuleBuilderOptions<T, TProperty> BooleanValue<T, TProperty>(this IRuleBuilder<T, TProperty> rule, bool strict = false) =>
        Set(rule, new AcceptanceValidator<T, TProperty>("BooleanValidator", value => PresenceState.IsBooleanLike(value, strict), skipNull: true));

    /// <summary>Fails when a non-null value does not match <paramref name="confirmation"/> (never leaks the secret in error messages).</summary>
    public static IRuleBuilderOptions<T, TProperty> Confirmed<T, TProperty>(
        this IRuleBuilder<T, TProperty> rule,
        Expression<Func<T, TProperty>> confirmation,
        IEqualityComparer<TProperty>? comparer = null) =>
        AddFieldCompare(rule, "ConfirmedValidator", confirmation, mustMatch: true, comparer);

    /// <summary>Fails when a non-null value does not match <paramref name="other"/> (Laravel <c>same</c>).</summary>
    public static IRuleBuilderOptions<T, TProperty> Same<T, TProperty>(
        this IRuleBuilder<T, TProperty> rule,
        Expression<Func<T, TProperty>> other,
        IEqualityComparer<TProperty>? comparer = null) =>
        AddFieldCompare(rule, "SameValidator", other, mustMatch: true, comparer);

    /// <summary>Fails when a non-null value matches <paramref name="other"/> (Laravel <c>different</c>).</summary>
    public static IRuleBuilderOptions<T, TProperty> Different<T, TProperty>(
        this IRuleBuilder<T, TProperty> rule,
        Expression<Func<T, TProperty>> other,
        IEqualityComparer<TProperty>? comparer = null) =>
        AddFieldCompare(rule, "DifferentValidator", other, mustMatch: false, comparer);

    /// <summary>Fails when the field is present or non-empty (including a set <see cref="PatchField{T}"/>).</summary>
    public static IRuleBuilderOptions<T, TProperty> Prohibited<T, TProperty>(this IRuleBuilder<T, TProperty> rule) =>
        Set(rule, new ProhibitedValidator<T, TProperty>());

    /// <summary>Prohibits the field when <paramref name="condition"/> returns true.</summary>
    public static IRuleBuilderOptions<T, TProperty> ProhibitedIf<T, TProperty>(this IRuleBuilder<T, TProperty> rule, Func<T, bool> condition) =>
        AddGuarded(rule, "ProhibitedValidator", condition, IsEmptyOrUnset);

    /// <summary>Prohibits the field unless <paramref name="condition"/> returns true.</summary>
    public static IRuleBuilderOptions<T, TProperty> ProhibitedUnless<T, TProperty>(this IRuleBuilder<T, TProperty> rule, Func<T, bool> condition)
    {
        ArgumentNullException.ThrowIfNull(condition);
        return AddGuarded(rule, "ProhibitedValidator", model => !condition(model), IsEmptyOrUnset);
    }

    /// <summary>Prohibits the field when <paramref name="other"/> is accepted.</summary>
    public static IRuleBuilderOptions<T, TProperty> ProhibitedIfAccepted<T, TProperty>(this IRuleBuilder<T, TProperty> rule, Func<T, object?> other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return AddGuarded(rule, "ProhibitedValidator", model => PresenceState.IsAccepted(other(model)), IsEmptyOrUnset);
    }

    /// <summary>Prohibits the field when <paramref name="other"/> is declined.</summary>
    public static IRuleBuilderOptions<T, TProperty> ProhibitedIfDeclined<T, TProperty>(this IRuleBuilder<T, TProperty> rule, Func<T, object?> other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return AddGuarded(rule, "ProhibitedValidator", model => PresenceState.IsDeclined(other(model)), IsEmptyOrUnset);
    }

    /// <summary>Fails when this field is filled and any of <paramref name="others"/> is also filled (Laravel <c>prohibits</c>).</summary>
    public static IRuleBuilderOptions<T, TProperty> Prohibits<T, TProperty>(
        this IRuleBuilder<T, TProperty> rule,
        params Func<T, object?>[] others)
    {
        ArgumentNullException.ThrowIfNull(others);
        if (others.Length == 0 || others.Any(static selector => selector is null))
        {
            throw new ArgumentException("At least one non-null field selector must be provided.", nameof(others));
        }

        return Set(rule, new PresenceValidator<T, TProperty>("ProhibitsValidator",
            (model, value) => !PresenceState.IsFilled(value) || others.All(selector => !PresenceState.IsFilled(selector(model)))));
    }

    /// <summary>Fails when <paramref name="exists"/> returns false for a non-null value.</summary>
    public static IRuleBuilderOptions<T, TProperty> ExistsAsync<T, TProperty>(this IRuleBuilder<T, TProperty> rule, Func<TProperty, CancellationToken, Task<bool>> exists)
    {
        ArgumentNullException.ThrowIfNull(exists);
        return rule.ExistsAsync((_, value, ct) => exists(value, ct));
    }

    /// <summary>Fails when <paramref name="exists"/> returns false for a non-null value.</summary>
    public static IRuleBuilderOptions<T, TProperty> ExistsAsync<T, TProperty>(this IRuleBuilder<T, TProperty> rule, Func<T, TProperty, CancellationToken, Task<bool>> exists) =>
        AddAsyncRule(rule, "ExistsValidator", exists);

    /// <summary>Fails when <paramref name="isUnique"/> returns false for a non-null value.</summary>
    public static IRuleBuilderOptions<T, TProperty> UniqueAsync<T, TProperty>(this IRuleBuilder<T, TProperty> rule, Func<TProperty, CancellationToken, Task<bool>> isUnique)
    {
        ArgumentNullException.ThrowIfNull(isUnique);
        return AddAsyncRule(rule, "UniqueValidator", (_, value, ct) => isUnique(value, ct));
    }

    /// <summary>Fails when <paramref name="isUnique"/> returns false for a non-null value.</summary>
    public static IRuleBuilderOptions<T, TProperty> UniqueAsync<T, TProperty>(this IRuleBuilder<T, TProperty> rule, Func<T, TProperty, CancellationToken, Task<bool>> isUnique) =>
        AddAsyncRule(rule, "UniqueValidator", isUnique);

    private static IRuleBuilderOptions<T, TProperty> Set<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        FluentValidation.Validators.IPropertyValidator<T, TProperty> validator) =>
        (rule ?? throw new ArgumentNullException(nameof(rule))).SetValidator(validator);

    private static IRuleBuilderOptions<T, TProperty> AddGuarded<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        string name,
        Func<T, bool> condition,
        Func<object?, bool> check)
    {
        ArgumentNullException.ThrowIfNull(condition);
        return Set(rule, new PresenceValidator<T, TProperty>(name, (model, value) => !condition(model) || check(value)));
    }

    private static IRuleBuilderOptions<T, TProperty> AddFieldCompare<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        string name,
        Expression<Func<T, TProperty>> other,
        bool mustMatch,
        IEqualityComparer<TProperty>? comparer) =>
        Set(rule, new FieldComparisonValidator<T, TProperty>(name, other, mustMatch, comparer));

    private static bool IsEmptyOrUnset(object? value) =>
        value is null
        || (PatchFieldType.IsPatchField(value.GetType())
            ? !PresenceState.IsPresent(value)
            : !PresenceState.IsFilled(value));

    private static IRuleBuilderOptions<T, TProperty> AddAsyncRule<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        string name,
        Func<T, TProperty, CancellationToken, Task<bool>> predicate)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(predicate);
        return rule.SetAsyncValidator(new AsyncExistenceValidator<T, TProperty>(name, predicate));
    }
}
