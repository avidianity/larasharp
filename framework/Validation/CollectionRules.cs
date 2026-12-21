using FluentValidation;
using Larasharp.Framework.Validation.Validators;
using System.Collections;

namespace Larasharp.Framework.Validation;

/// <summary>Collection rules that FluentValidation does not ship.</summary>
public static class CollectionRules
{
    /// <summary>Fails when the collection holds more than <paramref name="max"/> items.</summary>
    public static IRuleBuilderOptions<T, TCollection> MaxItems<T, TCollection>(this IRuleBuilder<T, TCollection> rule, int max)
        where TCollection : IEnumerable? =>
        (rule ?? throw new ArgumentNullException(nameof(rule))).SetValidator(new MaxItemsValidator<T, TCollection>(max));

    /// <summary>Fails when the collection holds fewer than <paramref name="min"/> items.</summary>
    public static IRuleBuilderOptions<T, TCollection> MinItems<T, TCollection>(this IRuleBuilder<T, TCollection> rule, int min)
        where TCollection : IEnumerable? =>
        (rule ?? throw new ArgumentNullException(nameof(rule))).SetValidator(MinItemsValidator<T, TCollection>.Create(min));

    /// <summary>Fails when the collection does not hold exactly <paramref name="count"/> items.</summary>
    public static IRuleBuilderOptions<T, TCollection> ExactItems<T, TCollection>(this IRuleBuilder<T, TCollection> rule, int count)
        where TCollection : IEnumerable? =>
        (rule ?? throw new ArgumentNullException(nameof(rule))).SetValidator(new ItemsRangeValidator<T, TCollection>(count, count, exact: true));

    /// <summary>Fails when the collection count is outside the inclusive range [<paramref name="min"/>, <paramref name="max"/>].</summary>
    public static IRuleBuilderOptions<T, TCollection> ItemsBetween<T, TCollection>(this IRuleBuilder<T, TCollection> rule, int min, int max)
        where TCollection : IEnumerable? =>
        (rule ?? throw new ArgumentNullException(nameof(rule))).SetValidator(new ItemsRangeValidator<T, TCollection>(min, max, exact: false));

    /// <summary>Fails when the collection contains duplicate items.</summary>
    public static IRuleBuilderOptions<T, TCollection> UniqueItems<T, TCollection>(
        this IRuleBuilder<T, TCollection> rule,
        IEqualityComparer? comparer = null)
        where TCollection : IEnumerable? =>
        (rule ?? throw new ArgumentNullException(nameof(rule))).SetValidator(new UniqueItemsValidator<T, TCollection>(comparer));
}
