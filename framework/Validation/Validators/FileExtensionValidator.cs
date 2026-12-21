using FluentValidation;
using FluentValidation.Validators;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Validates that an uploaded file name has one of the allowed extensions.</summary>
internal sealed class FileExtensionValidator<T> : PropertyValidator<T, IFormFile?>
{
    private readonly HashSet<string> allowed;
    private readonly string formattedList;

    public FileExtensionValidator(IEnumerable<string> extensions)
    {
        var normalized = ExtensionList.Normalize(extensions, nameof(extensions));
        allowed = new HashSet<string>(normalized, StringComparer.OrdinalIgnoreCase);
        formattedList = string.Join(", ", normalized);
    }

    public override string Name => "ExtensionsValidator";

    public override bool IsValid(ValidationContext<T> context, IFormFile? value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null)
        {
            return true;
        }

        context.MessageFormatter.AppendArgument("Values", formattedList);
        var ext = Path.GetExtension(value.FileName)?.TrimStart('.');
        return !string.IsNullOrEmpty(ext) && allowed.Contains(ext);
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}
