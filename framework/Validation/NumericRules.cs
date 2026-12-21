using FluentValidation;
using Larasharp.Framework.Validation.Validators;
using System.Globalization;

namespace Larasharp.Framework.Validation;

/// <summary>Laravel-style numeric, divisibility, decimal-precision, and digit-count validation rules.</summary>
public static class NumericRules
{
    /// <summary>Fails when a non-null number is not an exact multiple of <paramref name="factor"/>.</summary>
    public static IRuleBuilderOptions<T, TProperty> MultipleOf<T, TProperty>(this IRuleBuilder<T, TProperty> rule, decimal factor) =>
        Set(rule, new MultipleOfValidator<T, TProperty>(factor));

    /// <summary>Fails when a decimal or numeric string does not have exactly <paramref name="places"/> decimal places.</summary>
    public static IRuleBuilderOptions<T, TProperty> DecimalPlaces<T, TProperty>(this IRuleBuilder<T, TProperty> rule, int places) =>
        Set(rule, new DecimalPlacesValidator<T, TProperty>(places));

    /// <summary>Fails when a decimal or numeric string has fewer than <paramref name="min"/> or more than <paramref name="max"/> decimal places.</summary>
    public static IRuleBuilderOptions<T, TProperty> DecimalPlaces<T, TProperty>(this IRuleBuilder<T, TProperty> rule, int min, int max) =>
        Set(rule, new DecimalPlacesValidator<T, TProperty>(min, max));

    /// <summary>Fails when a non-negative integer or digit string does not have exactly <paramref name="length"/> digits.</summary>
    public static IRuleBuilderOptions<T, TProperty> Digits<T, TProperty>(this IRuleBuilder<T, TProperty> rule, int length) =>
        Set(rule, new DigitsValidator<T, TProperty>(length, length, exact: true));

    /// <summary>Fails when a non-negative integer or digit string digit count is outside [<paramref name="min"/>, <paramref name="max"/>].</summary>
    public static IRuleBuilderOptions<T, TProperty> DigitsBetween<T, TProperty>(this IRuleBuilder<T, TProperty> rule, int min, int max) =>
        Set(rule, new DigitsValidator<T, TProperty>(min, max));

    /// <summary>Fails when a non-negative integer or digit string has fewer than <paramref name="min"/> digits.</summary>
    public static IRuleBuilderOptions<T, TProperty> MinDigits<T, TProperty>(this IRuleBuilder<T, TProperty> rule, int min) =>
        Set(rule, new DigitsValidator<T, TProperty>(min, null));

    /// <summary>Fails when a non-negative integer or digit string has more than <paramref name="max"/> digits.</summary>
    public static IRuleBuilderOptions<T, TProperty> MaxDigits<T, TProperty>(this IRuleBuilder<T, TProperty> rule, int max) =>
        Set(rule, new DigitsValidator<T, TProperty>(null, max));

    /// <summary>Fails when a non-null string is not a valid invariant number.</summary>
    public static IRuleBuilderOptions<T, string?> Numeric<T>(this IRuleBuilder<T, string?> rule) =>
        Set(rule, new StringPredicateValidator<T>("NumericValidator",
            static value => value.Length > 0 && decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out _)));

    /// <summary>Fails when a non-null string is not a valid base-10 whole number (Laravel <c>integer</c>).</summary>
    public static IRuleBuilderOptions<T, string?> WholeNumber<T>(this IRuleBuilder<T, string?> rule) =>
        Set(rule, new StringPredicateValidator<T>("IntegerValidator",
            static value => value.Length > 0 && long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _)));

    private static IRuleBuilderOptions<T, TProperty> Set<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        FluentValidation.Validators.IPropertyValidator<T, TProperty> validator) =>
        (rule ?? throw new ArgumentNullException(nameof(rule))).SetValidator(validator);
}
