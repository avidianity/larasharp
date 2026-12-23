using FluentValidation;
using FluentValidation.Validators;
using System.Globalization;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Validates that a decimal or numeric string has a decimal scale within [<c>min</c>, <c>max</c>].</summary>
internal sealed class DecimalPlacesValidator<T, TProperty> : PropertyValidator<T, TProperty>
{
    private readonly int min;
    private readonly int max;
    private readonly bool exact;

    public DecimalPlacesValidator(int min, int? max = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(min);
        var upper = max ?? min;
        if (upper < min)
        {
            throw new ArgumentOutOfRangeException(nameof(max), max, "Maximum decimal places must not be less than minimum.");
        }

        this.min = min;
        this.max = upper;
        exact = max is null || upper == min;
    }

    public override string Name => exact ? "DecimalPlacesValidator" : "DecimalPlacesBetweenValidator";

    public override bool IsValid(ValidationContext<T> context, TProperty value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null)
        {
            return true;
        }

        context.MessageFormatter.AppendArgument("MinDecimal", min);
        context.MessageFormatter.AppendArgument("MaxDecimal", max);
        return TryGetScale(value, out var scale) && scale >= min && scale <= max;
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);

    private static bool TryGetScale(object value, out int scale)
    {
        if (value is string text && text.Length > 0
            && decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _))
        {
            var dot = text.IndexOf('.', StringComparison.Ordinal);
            scale = dot < 0 ? 0 : text.Length - dot - 1;
            return true;
        }

        if (value is not string && RulePattern.TryToDecimalSafe(value, out var dec))
        {
            scale = dec.Scale;
            return true;
        }

        scale = 0;
        return false;
    }
}
