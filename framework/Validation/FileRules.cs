using FluentValidation;
using Larasharp.Framework.Validation.Validators;

namespace Larasharp.Framework.Validation;

/// <summary>Laravel-style upload, size, extension, MIME, image, and dimension validation rules for <see cref="IFormFile"/>.</summary>
public static class FileRules
{
    /// <summary>Fails when the uploaded file has no file name or a negative length.</summary>
    public static IRuleBuilderOptions<T, IFormFile?> UploadedFile<T>(this IRuleBuilder<T, IFormFile?> rule) =>
        Set(rule, new UploadedFileValidator<T>());

    /// <summary>Fails when the uploaded file is smaller than <paramref name="minBytes"/>.</summary>
    public static IRuleBuilderOptions<T, IFormFile?> MinFileSize<T>(this IRuleBuilder<T, IFormFile?> rule, long minBytes) =>
        Set(rule, new FileSizeValidator<T>(minBytes, null));

    /// <summary>Fails when the uploaded file is larger than <paramref name="maxBytes"/>.</summary>
    public static IRuleBuilderOptions<T, IFormFile?> MaxFileSize<T>(this IRuleBuilder<T, IFormFile?> rule, long maxBytes) =>
        Set(rule, new FileSizeValidator<T>(null, maxBytes));

    /// <summary>Fails when the uploaded file length does not equal <paramref name="bytes"/>.</summary>
    public static IRuleBuilderOptions<T, IFormFile?> ExactFileSize<T>(this IRuleBuilder<T, IFormFile?> rule, long bytes) =>
        Set(rule, new FileSizeValidator<T>(bytes, bytes, exact: true));

    /// <summary>Fails when the uploaded file length falls outside [<paramref name="minBytes"/>, <paramref name="maxBytes"/>].</summary>
    public static IRuleBuilderOptions<T, IFormFile?> FileSizeBetween<T>(
        this IRuleBuilder<T, IFormFile?> rule,
        long minBytes,
        long maxBytes) =>
        Set(rule, new FileSizeValidator<T>(minBytes, maxBytes));

    /// <summary>Fails when the uploaded file's extension is not in <paramref name="extensions"/>.</summary>
    public static IRuleBuilderOptions<T, IFormFile?> Extensions<T>(
        this IRuleBuilder<T, IFormFile?> rule,
        params string[] extensions) =>
        Set(rule, new FileExtensionValidator<T>(extensions));

    /// <summary>Fails when the MIME type detected from the uploaded file's bytes does not match any of the extension aliases (e.g. <c>pdf</c>, <c>png</c>, <c>jpg</c>). Throws for extensions without content-based detection.</summary>
    public static IRuleBuilderOptions<T, IFormFile?> Mimes<T>(
        this IRuleBuilder<T, IFormFile?> rule,
        params string[] extensions) =>
        Set(rule, FileMimeTypeValidator<T>.ForExtensions(extensions));

    /// <summary>Fails when the MIME type detected from the uploaded file's bytes does not match <paramref name="mimeTypes"/> (supports wildcards such as <c>image/*</c>). The client-supplied Content-Type is never trusted on its own.</summary>
    public static IRuleBuilderOptions<T, IFormFile?> MimeTypes<T>(
        this IRuleBuilder<T, IFormFile?> rule,
        params string[] mimeTypes) =>
        Set(rule, FileMimeTypeValidator<T>.ForMimeTypes(mimeTypes));

    /// <summary>Fails when the uploaded file's header bytes are not a supported image format.</summary>
    public static IRuleBuilderOptions<T, IFormFile?> ImageFile<T>(
        this IRuleBuilder<T, IFormFile?> rule,
        bool allowSvg = false) =>
        Set(rule, new ImageFileValidator<T>(allowSvg, dimensions: null));

    /// <summary>Fails when the uploaded file is not a valid raster image or violates pixel dimension constraints.</summary>
    public static IRuleBuilderOptions<T, IFormFile?> ImageDimensions<T>(
        this IRuleBuilder<T, IFormFile?> rule,
        Action<ImageDimensionsRule> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var constraints = new ImageDimensionsRule();
        configure(constraints);
        return Set(rule, new ImageFileValidator<T>(allowSvg: false, constraints));
    }

    private static IRuleBuilderOptions<T, IFormFile?> Set<T>(
        IRuleBuilder<T, IFormFile?> rule,
        FluentValidation.Validators.IPropertyValidator<T, IFormFile?> validator) =>
        (rule ?? throw new ArgumentNullException(nameof(rule))).SetValidator(validator);
}
