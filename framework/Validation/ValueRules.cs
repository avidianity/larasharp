using FluentValidation;
using Larasharp.Framework.Validation.Validators;

namespace Larasharp.Framework.Validation;

/// <summary>Laravel-style membership, prohibition, existence, and uniqueness validation rules.</summary>
public static class ValueRules
{
    /// <summary>Fails when the value is not contained in <paramref name="allowed"/>.</summary>
    public static IRuleBuilderOptions<T, TProperty> In<T, TProperty>(
        this IRuleBuilder<T, TProperty> rule,
        params TProperty[] allowed) =>
        rule.In(allowed, null);

    /// <summary>Fails when the value is not contained in <paramref name="allowed"/>.</summary>
    public static IRuleBuilderOptions<T, TProperty> In<T, TProperty>(
        this IRuleBuilder<T, TProperty> rule,
        IEnumerable<TProperty> allowed,
        IEqualityComparer<TProperty>? comparer) =>
        (rule ?? throw new ArgumentNullException(nameof(rule)))
            .SetValidator(new AllowedValuesValidator<T, TProperty>(allowed, comparer));

    /// <summary>Fails when the value is contained in <paramref name="disallowed"/>.</summary>
    public static IRuleBuilderOptions<T, TProperty> NotIn<T, TProperty>(
        this IRuleBuilder<T, TProperty> rule,
        params TProperty[] disallowed) =>
        rule.NotIn(disallowed, null);

    /// <summary>Fails when the value is contained in <paramref name="disallowed"/>.</summary>
    public static IRuleBuilderOptions<T, TProperty> NotIn<T, TProperty>(
        this IRuleBuilder<T, TProperty> rule,
        IEnumerable<TProperty> disallowed,
        IEqualityComparer<TProperty>? comparer) =>
        (rule ?? throw new ArgumentNullException(nameof(rule)))
            .SetValidator(new DisallowedValuesValidator<T, TProperty>(disallowed, comparer));

    /// <summary>Fails when the field is present or non-empty (including a set <see cref="PatchField{T}"/>).</summary>
    public static IRuleBuilderOptions<T, TProperty> Prohibited<T, TProperty>(this IRuleBuilder<T, TProperty> rule) =>
        (rule ?? throw new ArgumentNullException(nameof(rule))).SetValidator(new ProhibitedValidator<T, TProperty>());

    /// <summary>Fails when <paramref name="exists"/> returns false for a non-null value.</summary>
    public static IRuleBuilderOptions<T, TProperty> ExistsAsync<T, TProperty>(
        this IRuleBuilder<T, TProperty> rule,
        Func<TProperty, CancellationToken, Task<bool>> exists) =>
        AddAsyncRule(rule, "ExistsValidator", exists);

    /// <summary>Fails when <paramref name="exists"/> returns false for a non-null value.</summary>
    public static IRuleBuilderOptions<T, TProperty> ExistsAsync<T, TProperty>(
        this IRuleBuilder<T, TProperty> rule,
        Func<T, TProperty, CancellationToken, Task<bool>> exists) =>
        AddAsyncRule(rule, "ExistsValidator", exists);

    /// <summary>Fails when <paramref name="isUnique"/> returns false for a non-null value.</summary>
    public static IRuleBuilderOptions<T, TProperty> UniqueAsync<T, TProperty>(
        this IRuleBuilder<T, TProperty> rule,
        Func<TProperty, CancellationToken, Task<bool>> isUnique) =>
        AddAsyncRule(rule, "UniqueValidator", isUnique);

    /// <summary>Fails when <paramref name="isUnique"/> returns false for a non-null value.</summary>
    public static IRuleBuilderOptions<T, TProperty> UniqueAsync<T, TProperty>(
        this IRuleBuilder<T, TProperty> rule,
        Func<T, TProperty, CancellationToken, Task<bool>> isUnique) =>
        AddAsyncRule(rule, "UniqueValidator", isUnique);

    private static IRuleBuilderOptions<T, TProperty> AddAsyncRule<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        string name,
        Func<TProperty, CancellationToken, Task<bool>> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return AddAsyncRule(rule, name, (_, value, ct) => predicate(value, ct));
    }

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
