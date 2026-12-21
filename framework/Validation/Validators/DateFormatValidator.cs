using FluentValidation;
using FluentValidation.Validators;
using System.Globalization;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Validates that a non-null string matches at least one exact date/time format.</summary>
internal sealed class DateFormatValidator<T> : PropertyValidator<T, string?>
{
    private readonly string[] formats;
    private readonly string formattedList;

    public DateFormatValidator(IEnumerable<string> formats)
    {
        ArgumentNullException.ThrowIfNull(formats);
        this.formats = formats.Where(static format => !string.IsNullOrWhiteSpace(format)).ToArray();
        if (this.formats.Length == 0)
        {
            throw new ArgumentException("At least one date format must be provided.", nameof(formats));
        }

        formattedList = string.Join(", ", this.formats);
    }

    public override string Name => "DateFormatValidator";

    public override bool IsValid(ValidationContext<T> context, string? value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null)
        {
            return true;
        }

        context.MessageFormatter.AppendArgument("Format", formattedList);
        return formats.Any(format =>
            DateOnly.TryParseExact(value, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            || DateTimeOffset.TryParseExact(value, format, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _));
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}
