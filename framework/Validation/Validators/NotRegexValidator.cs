using FluentValidation;
using FluentValidation.Validators;
using System.Text.RegularExpressions;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Fails when a non-null string matches the prohibited regular expression (Laravel <c>not_regex</c>).</summary>
internal sealed class NotRegexValidator<T> : PropertyValidator<T, string?>
{
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(2);
    private readonly Regex regex;
    private readonly bool skipEmpty;

    public NotRegexValidator(string pattern, RegexOptions options, bool skipEmpty = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(pattern);
        this.skipEmpty = skipEmpty;
        regex = new Regex(pattern, options, MatchTimeout);
    }

    public override string Name => "NotRegexValidator";

    public override bool IsValid(ValidationContext<T> context, string? value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null || (skipEmpty && value.Length == 0))
        {
            return true;
        }

        try
        {
            return !regex.IsMatch(value);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}
