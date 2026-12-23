using FluentValidation;
using FluentValidation.Validators;
using System.Globalization;
using System.Text;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Validates email addresses with RFC/strict/filter/filter_unicode/spoof modes while projecting OpenAPI <c>format: email</c>.</summary>
internal sealed class EmailModeValidator<T>(
    bool strictMode,
    bool asciiFilter,
    bool filterUnicode,
    bool spoofCheck,
    bool skipEmpty) : PropertyValidator<T, string?>, IEmailValidator
{
    private const int MaxTotalBytes = 254;
    private const int MaxLocalBytes = 64;
    private const string ForbiddenLocalChars = "()<>[]:;\\,\"";

    public override string Name => "EmailValidator";

    public override bool IsValid(ValidationContext<T> context, string? value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null || (skipEmpty && value.Length == 0)) return true;
        return value.Length > 0 && IsValidNonEmpty(value);
    }

    internal static bool TrySplitParts(string value, out string local, out string domain)
    {
        var at = value.IndexOf('@', StringComparison.Ordinal);
        if (at <= 0 || at == value.Length - 1 || value.IndexOf('@', at + 1, StringComparison.Ordinal) >= 0)
        {
            local = string.Empty;
            domain = string.Empty;
            return false;
        }

        local = value[..at];
        domain = value[(at + 1)..];
        return !local.Any(char.IsWhiteSpace) && !domain.Any(char.IsWhiteSpace);
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);

    private bool IsValidNonEmpty(string value)
    {
        if (Encoding.UTF8.GetByteCount(value) > MaxTotalBytes) return false;
        if (asciiFilter && !value.All(char.IsAscii)) return false;
        if (!TrySplitParts(value, out var local, out var domain)) return false;
        if (Encoding.UTF8.GetByteCount(local) > MaxLocalBytes) return false;
        if (spoofCheck && HasSpoofRisk(value)) return false;
        return HasValidLocal(local) && HasValidDomain(domain);
    }

    private static bool HasValidLocal(string local)
    {
        if (HasInvalidDots(local)) return false;
        foreach (var ch in local)
        {
            if (char.IsControl(ch) || ForbiddenLocalChars.Contains(ch, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private bool HasValidDomain(string domain)
    {
        if (!TryNormalizeDomain(domain, out var candidate)) return false;
        var needsDot = strictMode || asciiFilter || filterUnicode;
        if (needsDot && !candidate.Contains('.', StringComparison.Ordinal)) return false;
        return candidate.Split('.').All(IsValidAsciiDomainLabel);
    }

    private bool TryNormalizeDomain(string domain, out string candidate)
    {
        candidate = domain;
        if (HasInvalidDots(domain)) return false;
        if (asciiFilter || domain.All(char.IsAscii)) return true;
        return TryToAsciiDomain(domain, out candidate) && !HasInvalidDots(candidate);
    }

    private static bool TryToAsciiDomain(string domain, out string ascii)
    {
        try
        {
            ascii = new IdnMapping().GetAscii(domain);
            return ascii.Length > 0;
        }
        catch (ArgumentException)
        {
            ascii = string.Empty;
            return false;
        }
    }

    private static bool IsValidAsciiDomainLabel(string label)
    {
        if (label.Length is 0 or > 63 || label[0] == '-' || label[^1] == '-')
        {
            return false;
        }

        foreach (var ch in label)
        {
            if (!char.IsAsciiLetterOrDigit(ch) && ch != '-')
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasInvalidDots(string part) =>
        part.StartsWith('.', StringComparison.Ordinal)
        || part.EndsWith('.', StringComparison.Ordinal)
        || part.Contains("..", StringComparison.Ordinal);

    private static bool HasSpoofRisk(string value)
    {
        var hasLatin = false;
        var hasCyrillic = false;
        var hasGreek = false;

        foreach (var ch in value)
        {
            if (IsInvisibleOrBidi(ch)) return true;
            hasLatin |= IsLatin(ch);
            hasCyrillic |= IsCyrillic(ch);
            hasGreek |= IsGreek(ch);
        }

        return hasLatin && (hasCyrillic || hasGreek);
    }

    private static bool IsInvisibleOrBidi(char ch) =>
        ch is '\u061C' or '\u200E' or '\u200F'
        || (ch >= '\u202A' && ch <= '\u202E')
        || (ch >= '\u2066' && ch <= '\u2069')
        || CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.Format;

    private static bool IsLatin(char ch) => (ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z');

    private static bool IsCyrillic(char ch) => ch >= '\u0400' && ch <= '\u052F';

    private static bool IsGreek(char ch) => (ch >= '\u0370' && ch <= '\u03FF') || (ch >= '\u1F00' && ch <= '\u1FFF');
}
