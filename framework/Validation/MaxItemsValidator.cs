using Larasharp.Framework.Validation.Contracts;
using System.Collections;
using FluentValidation;
using FluentValidation.Validators;

namespace Larasharp.Framework.Validation;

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
