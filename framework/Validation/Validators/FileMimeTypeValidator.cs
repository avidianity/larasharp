using FluentValidation;
using FluentValidation.Validators;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Validates an uploaded file against MIME types (supporting wildcards) or extension-based MIME aliases.</summary>
internal sealed class FileMimeTypeValidator<T> : PropertyValidator<T, IFormFile?>
{
    private static readonly Dictionary<string, string[]> ExtensionMimes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["jpg"] = ["image/jpeg"],
        ["jpeg"] = ["image/jpeg"],
        ["png"] = ["image/png"],
        ["gif"] = ["image/gif"],
        ["webp"] = ["image/webp"],
        ["bmp"] = ["image/bmp"],
        ["avif"] = ["image/avif"],
        ["svg"] = ["image/svg+xml"],
        ["pdf"] = ["application/pdf"],
        ["txt"] = ["text/plain"],
        ["csv"] = ["text/csv", "text/plain", "application/vnd.ms-excel"],
        ["json"] = ["application/json", "text/json"],
        ["xml"] = ["application/xml", "text/xml"],
        ["zip"] = ["application/zip", "application/x-zip-compressed"],
        ["gz"] = ["application/gzip", "application/x-gzip"],
        ["mp3"] = ["audio/mpeg"],
        ["wav"] = ["audio/wav", "audio/x-wav"],
        ["mp4"] = ["video/mp4"],
        ["webm"] = ["video/webm"],
        ["doc"] = ["application/msword"],
        ["docx"] = ["application/vnd.openxmlformats-officedocument.wordprocessingml.document"],
        ["xls"] = ["application/vnd.ms-excel"],
        ["xlsx"] = ["application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"],
    };

    private readonly string[] allowedPatterns;
    private readonly string formattedList;
    private readonly string validatorName;

    private FileMimeTypeValidator(string validatorName, string[] allowedPatterns, string formattedList)
    {
        this.validatorName = validatorName;
        this.allowedPatterns = allowedPatterns;
        this.formattedList = formattedList;
    }

    public override string Name => validatorName;

    public static FileMimeTypeValidator<T> ForMimeTypes(IEnumerable<string> mimeTypes)
    {
        ArgumentNullException.ThrowIfNull(mimeTypes);
        var normalized = mimeTypes
            .Where(static mime => !string.IsNullOrWhiteSpace(mime))
            .Select(static mime => StripParameters(mime))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (normalized.Length == 0)
        {
            throw new ArgumentException("At least one MIME type must be provided.", nameof(mimeTypes));
        }

        return new FileMimeTypeValidator<T>("MimeTypesValidator", normalized, string.Join(", ", normalized));
    }

    public static FileMimeTypeValidator<T> ForExtensions(IEnumerable<string> extensions)
    {
        var names = ExtensionList.Normalize(extensions, nameof(extensions));
        var patterns = names
            .SelectMany(static name => ExtensionMimes.TryGetValue(name, out var mapped) ? mapped : [$"application/{name}"])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new FileMimeTypeValidator<T>("MimesValidator", patterns, string.Join(", ", names));
    }

    public override bool IsValid(ValidationContext<T> context, IFormFile? value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null)
        {
            return true;
        }

        context.MessageFormatter.AppendArgument("Values", formattedList);
        var detected = ImageHeader.Inspect(value, allowSvg: true)?.MimeType;
        var candidate = detected ?? StripParameters(value.ContentType);
        if (candidate.Length == 0)
        {
            return false;
        }

        return allowedPatterns.Any(pattern => MatchesPattern(candidate, pattern));
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);

    private static string StripParameters(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return string.Empty;
        }

        var semi = contentType.IndexOf(';', StringComparison.Ordinal);
        return (semi >= 0 ? contentType[..semi] : contentType).Trim();
    }

    private static bool MatchesPattern(string actual, string pattern)
    {
        if (pattern.EndsWith("/*", StringComparison.Ordinal))
        {
            return actual.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase);
        }

        return actual.Equals(pattern, StringComparison.OrdinalIgnoreCase);
    }
}
