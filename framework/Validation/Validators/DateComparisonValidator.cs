using FluentValidation;
using FluentValidation.Validators;
using System.Globalization;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Compares a nullable or non-nullable date/time property against a target date or <see cref="TimeProvider"/> reference.</summary>
internal sealed class DateComparisonValidator<T, TProperty, TTarget>(
    DateComparisonKind kind,
    Func<T, TTarget?> expectedProvider,
    string? displayLabel = null,
    bool dateOnly = false) : PropertyValidator<T, TProperty>
    where TTarget : struct, IComparable<TTarget>
{
    public override string Name => kind switch
    {
        DateComparisonKind.After => "AfterDateValidator",
        DateComparisonKind.AfterOrEqual => "AfterOrEqualDateValidator",
        DateComparisonKind.Before => "BeforeDateValidator",
        DateComparisonKind.BeforeOrEqual => "BeforeOrEqualDateValidator",
        _ => "DateEqualsValidator",
    };

    public override bool IsValid(ValidationContext<T> context, TProperty value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null || value is not TTarget actual)
        {
            return value is null;
        }

        var expected = expectedProvider(context.InstanceToValidate);
        if (expected is null)
        {
            return true;
        }

        context.MessageFormatter.AppendArgument("ComparisonDate", displayLabel ?? FormatDate(expected.Value));
        var order = Compare(actual, expected.Value, dateOnly);
        return kind switch
        {
            DateComparisonKind.After => order > 0,
            DateComparisonKind.AfterOrEqual => order >= 0,
            DateComparisonKind.Before => order < 0,
            DateComparisonKind.BeforeOrEqual => order <= 0,
            _ => order == 0,
        };
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);

    private static int Compare(TTarget actual, TTarget expected, bool compareDateOnly) =>
        compareDateOnly
            ? ToCalendarDate(actual).CompareTo(ToCalendarDate(expected))
            : actual.CompareTo(expected);

    private static DateOnly ToCalendarDate(TTarget value) => value switch
    {
        DateOnly date => date,
        DateTimeOffset dto => DateOnly.FromDateTime(dto.UtcDateTime),
        DateTime dt => DateOnly.FromDateTime(dt.Kind == DateTimeKind.Local ? dt.ToUniversalTime() : dt),
        _ => throw new InvalidOperationException($"Calendar date comparison does not support {typeof(TTarget).Name}."),
    };

    private static string FormatDate(TTarget value) => value switch
    {
        DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateTimeOffset dto => dto.ToString("O", CultureInfo.InvariantCulture),
        DateTime dt => dt.ToString("O", CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture)!,
    };
}
