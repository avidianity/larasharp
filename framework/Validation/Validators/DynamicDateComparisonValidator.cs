using FluentValidation;
using FluentValidation.Validators;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Validates Laravel date comparison rules (<c>after</c>, <c>before</c>, <c>date_equals</c>, etc.) with specific Laravel messages.</summary>
internal sealed class DynamicDateComparisonValidator<T, TProperty>(
    string op,
    string target,
    string displayLabel,
    bool skipEmpty = false) : PropertyValidator<T, TProperty>
{
    public override string Name => op switch
    {
        "after" => "AfterDateValidator",
        "after_or_equal" => "AfterOrEqualDateValidator",
        "before" => "BeforeDateValidator",
        "before_or_equal" => "BeforeOrEqualDateValidator",
        _ => "DateEqualsValidator",
    };

    public override bool IsValid(ValidationContext<T> context, TProperty value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null || (skipEmpty && value is string { Length: 0 }))
        {
            return true;
        }

        context.MessageFormatter.AppendArgument("ComparisonDate", displayLabel);
        return RulePattern.TryParseDate(value, out var actual)
            && RulePattern.TryResolveDateTarget(context.InstanceToValidate, target, out var expected)
            && RulePattern.CompareDates(actual, expected, op);
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}
