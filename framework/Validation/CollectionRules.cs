using System.Collections;
using FluentValidation;

namespace Larasharp.Framework.Validation;

/// <summary>Collection rules that FluentValidation does not ship.</summary>
public static class CollectionRules
{
    /// <summary>Fails when the collection holds more than <paramref name="max"/> items.</summary>
    public static IRuleBuilderOptions<T, TCollection> MaxItems<T, TCollection>(this IRuleBuilder<T, TCollection> rule, int max)
        where TCollection : IEnumerable? =>
        (rule ?? throw new ArgumentNullException(nameof(rule))).SetValidator(new MaxItemsValidator<T, TCollection>(max));
}
