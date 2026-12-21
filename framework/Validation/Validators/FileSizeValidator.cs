using FluentValidation;
using FluentValidation.Validators;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Validates <see cref="IFormFile.Length"/> against min, max, exact, or inclusive range byte bounds.</summary>
internal sealed class FileSizeValidator<T>(long? minBytes, long? maxBytes, bool exact = false) : PropertyValidator<T, IFormFile?>
{
    private readonly RangeBounds bounds = RangeBounds.Create(minBytes, maxBytes, exact, allowZero: true);

    public override string Name =>
        bounds.SelectName("ExactFileSizeValidator", "FileSizeBetweenValidator", "MinFileSizeValidator", "MaxFileSizeValidator");

    public override bool IsValid(ValidationContext<T> context, IFormFile? value)
    {
        ArgumentNullException.ThrowIfNull(context);
        return value is null || bounds.Contains(context, value.Length, "MinBytes", "MaxBytes", "ExactBytes");
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}
