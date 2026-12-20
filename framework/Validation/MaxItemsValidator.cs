using Larasharp.Framework.Validation.Contracts;
using System.Collections;
using FluentValidation;
using FluentValidation.Validators;

namespace Larasharp.Framework.Validation;

/// <summary>Fails when a collection holds more than a fixed number of items.</summary>
internal sealed class MaxItemsValidator<T, TCollection> : PropertyValidator<T, TCollection>, IMaxItemsValidator
    where TCollection : IEnumerable?
{
    public MaxItemsValidator(int max)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(max);
        Max = max;
    }

    public override string Name => "MaxItemsValidator";

    public int Max { get; }

    public override bool IsValid(ValidationContext<T> context, TCollection value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null)
        {
            return true;
        }

        context.MessageFormatter.AppendArgument("MaxItems", Max);
        var count = 0;
        foreach (var _ in value)
        {
            if (count == Max)
            {
                return false;
            }

            count++;
        }

        return true;
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}
