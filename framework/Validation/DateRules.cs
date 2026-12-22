using FluentValidation;
using Larasharp.Framework.Validation.Validators;
using System.Globalization;

namespace Larasharp.Framework.Validation;

/// <summary>Date, date-format, and fluent <c>Date(...)</c> validation rules.</summary>
public static class DateRules
{
    /// <summary>Fails when a non-null string cannot be parsed as a valid date or timestamp.</summary>
    public static IRuleBuilderOptions<T, string?> ValidDate<T>(this IRuleBuilder<T, string?> rule) =>
        (rule ?? throw new ArgumentNullException(nameof(rule)))
            .SetValidator(new StringPredicateValidator<T>("DateValidator", IsValidDateString));

    /// <summary>Fails when a non-null string does not match any of the exact <paramref name="formats"/>.</summary>
    public static IRuleBuilderOptions<T, string?> DateFormat<T>(this IRuleBuilder<T, string?> rule, params string[] formats) =>
        (rule ?? throw new ArgumentNullException(nameof(rule)))
            .SetValidator(new DateFormatValidator<T>(formats));

    /// <summary>Applies fluent date constraints to a non-nullable date/time property.</summary>
    public static IRuleBuilderOptions<T, TDate> Date<T, TDate>(
        this IRuleBuilder<T, TDate> rule,
        Action<DateRule<T, TDate>> configure)
        where TDate : struct, IComparable<TDate> =>
        BuildRule(rule, configure);

    /// <summary>Applies fluent date constraints to a nullable date/time property.</summary>
    public static IRuleBuilderOptions<T, TDate?> Date<T, TDate>(
        this IRuleBuilder<T, TDate?> rule,
        Action<DateRule<T, TDate>> configure)
        where TDate : struct, IComparable<TDate> =>
        BuildRule(rule, configure);

    private static IRuleBuilderOptions<T, TProperty> BuildRule<T, TProperty, TDate>(
        IRuleBuilder<T, TProperty> rule,
        Action<DateRule<T, TDate>> configure)
        where TDate : struct, IComparable<TDate>
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new DateRule<T, TDate>();
        configure(builder);
        var validator = new DateRuleValidator<T, TProperty, TDate>(builder);
        return rule.SetValidator(validator).Configure(validationRule => validator.AttachComponent(validationRule.Current));
    }

    private static bool IsValidDateString(string value) =>
        value.Length > 0
        && (DateOnly.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            || DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _));
}
