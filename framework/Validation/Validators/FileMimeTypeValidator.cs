using FluentValidation;
using FluentValidation.Validators;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>
/// Validates an uploaded file against MIME types (supporting wildcards) or extension-based MIME aliases.
/// The MIME type always comes from the file bytes; a client-supplied Content-Type never makes an upload pass on its own.
/// </summary>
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
        ["csv"] = ["text/csv", "text/plain"],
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
        ["ppt"] = ["application/vnd.ms-powerpoint"],
        ["pptx"] = ["application/vnd.openxmlformats-officedocument.presentationml.presentation"],
        ["html"] = ["text/html"],
        ["htm"] = ["text/html"],
    };

    private static readonly Dictionary<string, string> CanonicalMimes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["image/jpg"] = "image/jpeg",
        ["text/json"] = "application/json",
        ["text/xml"] = "application/xml",
        ["application/x-zip-compressed"] = "application/zip",
        ["application/x-gzip"] = "application/gzip",
        ["audio/x-wav"] = "audio/wav",
        ["audio/wave"] = "audio/wav",
        ["audio/vnd.wave"] = "audio/wav",
        ["audio/mp3"] = "audio/mpeg",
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
            .Select(static mime => Canonicalize(StripParameters(mime)))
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
        var unknown = names.Where(static name => !ExtensionMimes.ContainsKey(name)).ToArray();
        if (unknown.Length > 0)
        {
            throw new ArgumentException(
                $"No content-based MIME detection exists for extension(s): {string.Join(", ", unknown)}. Use MimeTypes or Extensions instead.",
                nameof(extensions));
        }

        var patterns = names
            .SelectMany(static name => ExtensionMimes[name])
            .Select(Canonicalize)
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
        var detected = FileTypeDetector.Detect(value, Canonicalize(StripParameters(value.ContentType)));
        return detected is not null && allowedPatterns.Any(pattern => MatchesPattern(detected, pattern));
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

    private static string Canonicalize(string mime) =>
        CanonicalMimes.TryGetValue(mime, out var canonical) ? canonical : mime;

    private static bool MatchesPattern(string actual, string pattern)
    {
        if (pattern.EndsWith("/*", StringComparison.Ordinal))
        {
            return actual.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase);
        }

        return actual.Equals(pattern, StringComparison.OrdinalIgnoreCase);
    }
}
