using FluentValidation;
using FluentValidation.Validators;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Validates that a non-null string matches at least one exact date/time format (supporting both .NET and PHP tokens).</summary>
internal sealed class DateFormatValidator<T> : PropertyValidator<T, string?>
{
    private static readonly Regex NoColonOffsetPattern = new(@"([+-]\d{2})(\d{2})(?=$|\s)", RegexOptions.Compiled);

    private readonly (string Format, bool HasNoColonOffset)[] normalizedFormats;
    private readonly string formattedList;
    private readonly bool skipEmpty;

    public DateFormatValidator(IEnumerable<string> formats, bool skipEmpty = false)
    {
        ArgumentNullException.ThrowIfNull(formats);
        var raw = formats.Where(static format => !string.IsNullOrWhiteSpace(format)).ToArray();
        if (raw.Length == 0)
        {
            throw new ArgumentException("At least one date format must be provided.", nameof(formats));
        }

        this.skipEmpty = skipEmpty;
        formattedList = string.Join(", ", raw);
        normalizedFormats = raw
            .Select(static f => (RulePattern.ToDotNetDateFormat(f), RulePattern.HasPhpOffsetWithoutColon(f)))
            .ToArray();
    }

    public override string Name => "DateFormatValidator";

    public override bool IsValid(ValidationContext<T> context, string? value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null || (skipEmpty && value.Length == 0))
        {
            return true;
        }

        context.MessageFormatter.AppendArgument("Format", formattedList);
        return normalizedFormats.Any(entry => MatchesFormat(value, entry.Format, entry.HasNoColonOffset));
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);

    private static bool MatchesFormat(string value, string format, bool hasNoColonOffset)
    {
        if (hasNoColonOffset)
        {
            if (!NoColonOffsetPattern.IsMatch(value))
            {
                return false;
            }

            var normalized = NoColonOffsetPattern.Replace(value, "$1:$2");
            return DateTimeOffset.TryParseExact(normalized, format, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _);
        }

        return DateOnly.TryParseExact(value, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            || DateTimeOffset.TryParseExact(value, format, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _);
    }
}
