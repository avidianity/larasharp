using FluentValidation;
using FluentValidation.Validators;
using Larasharp.Framework.Validation.Contracts;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Fails when a string is not an absolute URL matching allowed schemes (default HTTP/HTTPS).</summary>
internal sealed class UrlValidator<T> : PropertyValidator<T, string?>, IFormatValidator
{
    private readonly HashSet<string> schemes;
    private readonly bool skipEmpty;

    public UrlValidator(bool requireHttps, bool skipEmpty = false)
        : this(requireHttps ? [Uri.UriSchemeHttps] : [Uri.UriSchemeHttp, Uri.UriSchemeHttps], skipEmpty)
    {
    }

    public UrlValidator(IEnumerable<string> allowedSchemes, bool skipEmpty = false)
    {
        ArgumentNullException.ThrowIfNull(allowedSchemes);
        this.skipEmpty = skipEmpty;
        var normalized = allowedSchemes
            .Where(static scheme => !string.IsNullOrWhiteSpace(scheme))
            .Select(static scheme => scheme.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (normalized.Length == 0)
        {
            throw new ArgumentException("At least one URL scheme must be provided.", nameof(allowedSchemes));
        }

        schemes = new HashSet<string>(normalized, StringComparer.OrdinalIgnoreCase);
    }

    public override string Name => "UrlValidator";

    public string Format => "uri";

    public override bool IsValid(ValidationContext<T> context, string? value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null || (skipEmpty && value.Length == 0))
        {
            return true;
        }

        return Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && !string.IsNullOrWhiteSpace(uri.Host)
            && schemes.Contains(uri.Scheme);
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}
