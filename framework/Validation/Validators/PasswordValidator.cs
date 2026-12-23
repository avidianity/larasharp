using FluentValidation;
using FluentValidation.Internal;
using FluentValidation.Results;
using FluentValidation.Validators;
using Larasharp.Framework.Validation.Contracts;
using System.Globalization;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Validates a password against configured <see cref="PasswordRule"/> complexity constraints.</summary>
internal sealed class PasswordValidator<T>(PasswordRule policy) : PropertyValidator<T, string?>, IMinLengthValidator
{
    [ThreadStatic]
    private static bool probingCustomMessage;
    [ThreadStatic]
    private static bool defaultTemplateUsed;

    private IRuleComponent<T, string?>? component;

    public override string Name => "PasswordValidator";

    public int MinLength => policy.MinLength;

    public void AttachComponent(IRuleComponent<T, string?> ruleComponent) => component = ruleComponent;

    public override bool IsValid(ValidationContext<T> context, string? value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null)
            return true;

        var failures = CollectFailures(value);
        if (failures.Count == 0)
            return true;

        context.MessageFormatter.AppendArgument("MinLength", policy.MinLength);
        if (HasCustomMessage(context, value))
            return false;

        foreach (var (key, minLength) in failures)
            AddSubFailure(context, key, minLength);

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

    private List<(string Key, int? MinLength)> CollectFailures(string value)
    {
        var failures = new List<(string Key, int? MinLength)>();
        AddIfFailed(failures, value.Length >= policy.MinLength, "PasswordMinValidator", policy.MinLength);
        AddIfFailed(failures, !policy.RequireLetters || value.Any(char.IsLetter), "PasswordLettersValidator");
        AddIfFailed(failures, !policy.RequireMixedCase || HasMixedCase(value), "PasswordMixedCaseValidator");
        AddIfFailed(failures, !policy.RequireNumbers || value.Any(char.IsDigit), "PasswordNumbersValidator");
        AddIfFailed(failures, !policy.RequireSymbols || value.Any(static ch => !char.IsLetterOrDigit(ch)), "PasswordSymbolsValidator");
        return failures;
    }

    private static void AddIfFailed(List<(string Key, int? MinLength)> failures, bool passed, string key, int? minLength = null)
    {
        if (!passed)
            failures.Add((key, minLength));
    }

    private static bool HasMixedCase(string value) =>
        value.Any(char.IsUpper) && value.Any(char.IsLower);

    private bool HasCustomMessage(ValidationContext<T> context, string? value)
    {
        if (component is not RuleComponent<T, string?> ruleComponent)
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

    private void AddSubFailure(ValidationContext<T> context, string key, int? minLength)
    {
        var template = ValidatorOptions.Global.LanguageManager.GetString(key);
        var message = template.Replace("{PropertyName}", context.DisplayName, StringComparison.Ordinal);
        if (minLength is { } min)
            message = message.Replace("{MinLength}", min.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

        context.AddFailure(new ValidationFailure(context.PropertyPath, message)
        {
            ErrorCode = component?.ErrorCode ?? key,
        });
        ValidationSetup.MarkFieldFailed(context, context.PropertyPath);
    }
}
