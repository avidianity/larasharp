using FluentValidation;
using FluentValidation.Validators;
using Larasharp.Framework.Validation.Contracts;
using System.Globalization;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Validates that a numeric value is an exact multiple of <see cref="Factor"/>.</summary>
internal sealed class MultipleOfValidator<T, TProperty> : PropertyValidator<T, TProperty>, IMultipleOfValidator
{
    public MultipleOfValidator(decimal factor)
    {
        if (factor <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(factor), factor, "Factor must be greater than zero.");
        }

        Factor = factor;
    }

    public override string Name => "MultipleOfValidator";

    public decimal Factor { get; }

    public override bool IsValid(ValidationContext<T> context, TProperty value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null)
        {
            return true;
        }

        context.MessageFormatter.AppendArgument("Value", Factor.ToString(CultureInfo.InvariantCulture));
        return RulePattern.TryToDecimalSafe(value, out var number) && number % Factor == 0m;
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}
