using FluentValidation;
using FluentValidation.Validators;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Runs a fluent <see cref="DateRule{T, TDate}"/> check list and reports localized Laravel date errors.</summary>
internal sealed class DateRuleValidator<T, TProperty, TDate>(DateRule<T, TDate> rule) : PropertyValidator<T, TProperty>
    where TDate : struct, IComparable<TDate>
{
    public override string Name => "DateValidator";

    public override bool IsValid(ValidationContext<T> context, TProperty value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null)
        {
            return true;
        }

        foreach (var (kind, expected, label) in rule.Checks)
        {
            var single = new DateComparisonValidator<T, TProperty, TDate>(kind, expected, label);
            if (!single.IsValid(context, value))
            {
                context.MessageFormatter.AppendPropertyName(context.DisplayName);
                var template = ValidatorOptions.Global.LanguageManager.GetString(single.Name);
                var message = context.MessageFormatter.BuildMessage(template);
                context.AddFailure(context.PropertyPath, message);
            }
        }

        return true;
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}
