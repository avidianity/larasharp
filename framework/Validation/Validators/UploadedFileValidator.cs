using FluentValidation;
using FluentValidation.Validators;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Validates that a non-null <see cref="IFormFile"/> represents an uploaded file.</summary>
internal sealed class UploadedFileValidator<T> : PropertyValidator<T, IFormFile?>
{
    public override string Name => "UploadedFileValidator";

    public override bool IsValid(ValidationContext<T> context, IFormFile? value)
    {
        ArgumentNullException.ThrowIfNull(context);
        return value is null || (value.Length >= 0 && !string.IsNullOrWhiteSpace(value.FileName));
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}
