using FluentValidation;
using Larasharp.Framework.Validation.Validators;
using System.Collections;

namespace Larasharp.Framework.Validation;

/// <summary>Laravel-style collection and dictionary validation rules that FluentValidation does not ship.</summary>
public static class CollectionRules
{
    /// <summary>Fails when the collection holds more than <paramref name="max"/> items.</summary>
    public static IRuleBuilderOptions<T, TCollection> MaxItems<T, TCollection>(this IRuleBuilder<T, TCollection> rule, int max)
        where TCollection : IEnumerable? =>
        Set(rule, new MaxItemsValidator<T, TCollection>(max));

    /// <summary>Fails when the collection holds fewer than <paramref name="min"/> items.</summary>
    public static IRuleBuilderOptions<T, TCollection> MinItems<T, TCollection>(this IRuleBuilder<T, TCollection> rule, int min)
        where TCollection : IEnumerable? =>
        Set(rule, MinItemsValidator<T, TCollection>.Create(min));

    /// <summary>Fails when the collection does not hold exactly <paramref name="count"/> items.</summary>
    public static IRuleBuilderOptions<T, TCollection> ExactItems<T, TCollection>(this IRuleBuilder<T, TCollection> rule, int count)
        where TCollection : IEnumerable? =>
        Set(rule, new ItemsRangeValidator<T, TCollection>(count, count, exact: true));

    /// <summary>Fails when the collection count is outside the inclusive range [<paramref name="min"/>, <paramref name="max"/>].</summary>
    public static IRuleBuilderOptions<T, TCollection> ItemsBetween<T, TCollection>(this IRuleBuilder<T, TCollection> rule, int min, int max)
        where TCollection : IEnumerable? =>
        Set(rule, new ItemsRangeValidator<T, TCollection>(min, max, exact: false));

    /// <summary>Fails when the collection contains duplicate items.</summary>
    public static IRuleBuilderOptions<T, TCollection> UniqueItems<T, TCollection>(
        this IRuleBuilder<T, TCollection> rule,
        IEqualityComparer? comparer = null)
        where TCollection : IEnumerable? =>
        Set(rule, new UniqueItemsValidator<T, TCollection>(comparer));

    /// <summary>Fails when the collection does not contain all of <paramref name="required"/> (Laravel <c>contains</c>).</summary>
    public static IRuleBuilderOptions<T, TCollection> Contains<T, TCollection, TItem>(
        this IRuleBuilder<T, TCollection> rule,
        params TItem[] required)
        where TCollection : IEnumerable<TItem>? =>
        AddContains(rule, required, negated: false, comparer: null);

    /// <summary>Fails when the collection does not contain all of <paramref name="required"/> using <paramref name="comparer"/>.</summary>
    public static IRuleBuilderOptions<T, TCollection> Contains<T, TCollection, TItem>(
        this IRuleBuilder<T, TCollection> rule,
        IEnumerable<TItem> required,
        IEqualityComparer<TItem>? comparer)
        where TCollection : IEnumerable<TItem>? =>
        AddContains(rule, required, negated: false, comparer);

    /// <summary>Fails when the collection contains any of <paramref name="forbidden"/> (Laravel <c>doesnt_contain</c>).</summary>
    public static IRuleBuilderOptions<T, TCollection> DoesntContain<T, TCollection, TItem>(
        this IRuleBuilder<T, TCollection> rule,
        params TItem[] forbidden)
        where TCollection : IEnumerable<TItem>? =>
        AddContains(rule, forbidden, negated: true, comparer: null);

    /// <summary>Fails when the collection contains any of <paramref name="forbidden"/> using <paramref name="comparer"/>.</summary>
    public static IRuleBuilderOptions<T, TCollection> DoesntContain<T, TCollection, TItem>(
        this IRuleBuilder<T, TCollection> rule,
        IEnumerable<TItem> forbidden,
        IEqualityComparer<TItem>? comparer)
        where TCollection : IEnumerable<TItem>? =>
        AddContains(rule, forbidden, negated: true, comparer);

    /// <summary>Fails when the dictionary does not contain at least one of <paramref name="keys"/> (Laravel <c>in_array_keys</c>).</summary>
    public static IRuleBuilderOptions<T, TDict> HasAnyKey<T, TDict, TKey>(
        this IRuleBuilder<T, TDict> rule,
        params TKey[] keys)
        where TDict : IEnumerable?
        where TKey : notnull =>
        Set(rule, new DictionaryKeysValidator<T, TDict, TKey>(keys, requireAll: false));

    /// <summary>Fails when the dictionary does not contain every key in <paramref name="keys"/> (Laravel <c>required_array_keys</c>).</summary>
    public static IRuleBuilderOptions<T, TDict> HasAllKeys<T, TDict, TKey>(
        this IRuleBuilder<T, TDict> rule,
        params TKey[] keys)
        where TDict : IEnumerable?
        where TKey : notnull =>
        Set(rule, new DictionaryKeysValidator<T, TDict, TKey>(keys, requireAll: true));

    private static IRuleBuilderOptions<T, TCollection> AddContains<T, TCollection, TItem>(
        IRuleBuilder<T, TCollection> rule,
        IEnumerable<TItem> items,
        bool negated,
        IEqualityComparer<TItem>? comparer)
        where TCollection : IEnumerable<TItem>? =>
        Set(rule, new CollectionContainsValidator<T, TCollection, TItem>(items, negated, comparer));

    private static IRuleBuilderOptions<T, TProperty> Set<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        FluentValidation.Validators.IPropertyValidator<T, TProperty> validator) =>
        (rule ?? throw new ArgumentNullException(nameof(rule))).SetValidator(validator);
}
