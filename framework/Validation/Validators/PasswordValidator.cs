using FluentValidation;
using FluentValidation.Validators;
using Larasharp.Framework.Validation.Contracts;
using System.Globalization;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Validates a password against configured <see cref="PasswordRule"/> complexity constraints.</summary>
internal sealed class PasswordValidator<T>(PasswordRule policy) : PropertyValidator<T, string?>, IMinLengthValidator
{
    public override string Name => "PasswordValidator";

    public int MinLength => policy.MinLength;

    public override bool IsValid(ValidationContext<T> context, string? value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null)
        {
            return true;
        }

        Check(context, value.Length >= policy.MinLength, "PasswordMinValidator", policy.MinLength);
        Check(context, !policy.RequireLetters || value.Any(char.IsLetter), "PasswordLettersValidator");
        Check(context, !policy.RequireMixedCase || (value.Any(char.IsUpper) && value.Any(char.IsLower)), "PasswordMixedCaseValidator");
        Check(context, !policy.RequireNumbers || value.Any(char.IsDigit), "PasswordNumbersValidator");
        Check(context, !policy.RequireSymbols || value.Any(static ch => !char.IsLetterOrDigit(ch)), "PasswordSymbolsValidator");
        return true;
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);

    private static void Check(ValidationContext<T> context, bool passed, string key, int? minLength = null)
    {
        if (passed)
        {
            return;
        }

        var template = ValidatorOptions.Global.LanguageManager.GetString(key);
        var message = template.Replace("{PropertyName}", context.DisplayName, StringComparison.Ordinal);
        if (minLength is { } min)
        {
            message = message.Replace("{MinLength}", min.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        context.AddFailure(context.PropertyPath, message);
    }
}
