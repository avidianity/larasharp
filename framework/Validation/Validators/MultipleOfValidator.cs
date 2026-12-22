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
        return TryToDecimal(value, out var number) && number % Factor == 0m;
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);

    private static bool TryToDecimal(object value, out decimal result)
    {
        switch (value)
        {
            case decimal dec:
                result = dec;
                return true;
            case int i:
                result = i;
                return true;
            case long l:
                result = l;
                return true;
            case double d when double.IsFinite(d):
                return TryConvert(() => Convert.ToDecimal(d, CultureInfo.InvariantCulture), out result);
            case float f when float.IsFinite(f):
                return TryConvert(() => Convert.ToDecimal(f, CultureInfo.InvariantCulture), out result);
            default:
                result = 0m;
                return false;
        }
    }

    private static bool TryConvert(Func<decimal> convert, out decimal result)
    {
        try
        {
            result = convert();
            return true;
        }
        catch (OverflowException)
        {
            result = 0m;
            return false;
        }
    }
}
