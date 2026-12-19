using System.Collections;
using FluentValidation;
using FluentValidation.Validators;

namespace Larasharp.Host.Http;

/// <summary>A collection rule that the contract reports as <c>maxItems</c>.</summary>
internal interface IMaxItemsValidator : IPropertyValidator
{
    int Max { get; }
}

/// <summary>Fails when a collection holds more than a fixed number of items.</summary>
internal sealed class MaxItemsValidator<T, TCollection>(int max) : PropertyValidator<T, TCollection>, IMaxItemsValidator
    where TCollection : IEnumerable?
{
    public override string Name => "MaxItemsValidator";

    public int Max { get; } = max;

    public override bool IsValid(ValidationContext<T> context, TCollection value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null)
        {
            return true;
        }

        var count = value.Cast<object?>().Take(Max + 1).Count();
        context.MessageFormatter.AppendArgument("MaxItems", Max);
        return count <= Max;
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}

/// <summary>Collection rules that FluentValidation does not ship.</summary>
internal static class CollectionRules
{
    /// <summary>Fails when the collection holds more than <paramref name="max"/> items.</summary>
    public static IRuleBuilderOptions<T, TCollection> MaxItems<T, TCollection>(this IRuleBuilder<T, TCollection> rule, int max)
        where TCollection : IEnumerable? =>
        rule.SetValidator(new MaxItemsValidator<T, TCollection>(max));
}
