using FluentValidation;
using FluentValidation.Validators;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Validates that an uploaded file is a genuine image (by magic bytes) and optionally satisfies pixel dimensions.</summary>
internal sealed class ImageFileValidator<T>(bool allowSvg, ImageDimensionsRule? dimensions) : PropertyValidator<T, IFormFile?>
{
    public override string Name => dimensions is null ? "ImageFileValidator" : "ImageDimensionsValidator";

    public override bool IsValid(ValidationContext<T> context, IFormFile? value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null)
        {
            return true;
        }

        var info = ImageHeader.Inspect(value, allowSvg);
        if (info is null)
        {
            return false;
        }

        return dimensions is null || dimensions.Matches(info.Value.Width, info.Value.Height);
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}
