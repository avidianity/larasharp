using FluentValidation;
using FluentValidation.Validators;
using System.Text.RegularExpressions;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Validates a string against a regular expression with a timeout, treating timeouts as validation failures.</summary>
internal sealed class RegexMatchValidator<T> : PropertyValidator<T, string?>, IRegularExpressionValidator
{
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(2);
    private readonly Regex regex;
    private readonly bool skipEmpty;

    public RegexMatchValidator(string pattern, RegexOptions options, bool skipEmpty = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(pattern);
        Expression = options == RegexOptions.None ? pattern : string.Empty;
        this.skipEmpty = skipEmpty;
        regex = new Regex(pattern, options, MatchTimeout);
    }

    public override string Name => "RegularExpressionValidator";

    public string Expression { get; }

    public override bool IsValid(ValidationContext<T> context, string? value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null || (skipEmpty && value.Length == 0))
        {
            return true;
        }

        try
        {
            return regex.IsMatch(value);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}
