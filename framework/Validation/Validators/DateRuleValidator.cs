using FluentValidation;
using FluentValidation.Internal;
using FluentValidation.Results;
using FluentValidation.Validators;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Runs a fluent <see cref="DateRule{T, TDate}"/> check list and reports localized Laravel date errors.</summary>
internal sealed class DateRuleValidator<T, TProperty, TDate>(DateRule<T, TDate> rule) : PropertyValidator<T, TProperty>
    where TDate : struct, IComparable<TDate>
{
    [ThreadStatic]
    private static bool probingCustomMessage;
    [ThreadStatic]
    private static bool defaultTemplateUsed;

    private IRuleComponent<T, TProperty>? component;

    public override string Name => "DateValidator";

    public void AttachComponent(IRuleComponent<T, TProperty> ruleComponent) => component = ruleComponent;

    public override bool IsValid(ValidationContext<T> context, TProperty value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null)
            return true;

        var failed = CollectFailures(context, value);
        if (failed.Count == 0)
            return true;

        if (HasCustomMessage(context, value))
            return false;

        foreach (var (errorCode, message) in failed)
        {
            context.AddFailure(new ValidationFailure(context.PropertyPath, message)
            {
                ErrorCode = component?.ErrorCode ?? errorCode,
            });
            ValidationSetup.MarkFieldFailed(context, context.PropertyPath);
        }

        return true;
    }

    protected override string GetDefaultMessageTemplate(string errorCode)
    {
        if (probingCustomMessage)
        {
            defaultTemplateUsed = true;
            return string.Empty;
        }

        return Localized(errorCode, Name);
    }

    private List<(string ErrorCode, string Message)> CollectFailures(ValidationContext<T> context, TProperty value)
    {
        var failures = new List<(string ErrorCode, string Message)>();
        foreach (var (kind, expected, label, dateOnly) in rule.Checks)
        {
            var single = new DateComparisonValidator<T, TProperty, TDate>(kind, expected, label, dateOnly);
            if (!single.IsValid(context, value))
            {
                context.MessageFormatter.AppendPropertyName(context.DisplayName);
                var template = ValidatorOptions.Global.LanguageManager.GetString(single.Name);
                var message = context.MessageFormatter.BuildMessage(template);
                failures.Add((single.Name, message));
            }
        }

        return failures;
    }

    private bool HasCustomMessage(ValidationContext<T> context, TProperty value)
    {
        if (component is not RuleComponent<T, TProperty> ruleComponent)
            return false;

        probingCustomMessage = true;
        defaultTemplateUsed = false;
        try
        {
            _ = ruleComponent.GetErrorMessage(context, value);
            return !defaultTemplateUsed;
        }
        finally
        {
            probingCustomMessage = false;
        }
    }
}
