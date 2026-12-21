using FluentValidation;
using FluentValidation.Validators;
using System.Text.RegularExpressions;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Fails when a non-null string matches the prohibited regular expression (Laravel <c>not_regex</c>).</summary>
internal sealed class NotRegexValidator<T> : PropertyValidator<T, string?>
{
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(2);
    private readonly Regex regex;

    public NotRegexValidator(string pattern, RegexOptions options)
    {
        ArgumentException.ThrowIfNullOrEmpty(pattern);
        regex = new Regex(pattern, options, MatchTimeout);
    }

    public override string Name => "NotRegexValidator";

    public override bool IsValid(ValidationContext<T> context, string? value)
    {
        ArgumentNullException.ThrowIfNull(context);
        return value is null || !regex.IsMatch(value);
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}
