using FluentValidation;
using FluentValidation.Validators;
using System.Globalization;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Validates that an integer or digit string has a digit count matching exact, min, max, or range bounds.</summary>
internal sealed class DigitsValidator<T, TProperty>(int? min, int? max, bool exact = false) : PropertyValidator<T, TProperty>
{
    private readonly RangeBounds bounds = RangeBounds.Create(min, max, exact, allowZero: false);

    public override string Name =>
        bounds.SelectName("DigitsValidator", "DigitsBetweenValidator", "MinDigitsValidator", "MaxDigitsValidator");

    public override bool IsValid(ValidationContext<T> context, TProperty value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null)
        {
            return true;
        }

        return TryCountDigits(value, out var count)
            && bounds.Contains(context, count, "MinDigits", "MaxDigits", "Digits");
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);

    private static bool TryCountDigits(object value, out int count)
    {
        var text = value switch
        {
            int i when i >= 0 => i.ToString(CultureInfo.InvariantCulture),
            long l when l >= 0 => l.ToString(CultureInfo.InvariantCulture),
            string s when s.Length > 0 && s.All(static ch => ch is >= '0' and <= '9') => s,
            _ => null,
        };
        count = text?.Length ?? 0;
        return text is not null;
    }
}
