using FluentValidation;
using Larasharp.Framework.Validation.Validators;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Larasharp.Framework.Validation;

/// <summary>Laravel-style string format, character-class, affix, and syntax validation rules.</summary>
public static class FormatRules
{
    /// <summary>Fails when the string is not an absolute HTTP or HTTPS URL.</summary>
    public static IRuleBuilderOptions<T, string?> Url<T>(this IRuleBuilder<T, string?> rule, bool requireHttps = false) =>
        Set(rule, new UrlValidator<T>(requireHttps));

    /// <summary>Fails when the string is not an absolute URL matching one of <paramref name="schemes"/>.</summary>
    public static IRuleBuilderOptions<T, string?> Url<T>(this IRuleBuilder<T, string?> rule, params string[] schemes) =>
        Set(rule, new UrlValidator<T>(schemes));

    /// <summary>Fails when the string is not an active HTTP/HTTPS URL whose host resolves via DNS (Laravel <c>active_url</c>).</summary>
    public static IRuleBuilderOptions<T, string?> ActiveUrlAsync<T>(
        this IRuleBuilder<T, string?> rule,
        Func<string, CancellationToken, Task<bool>>? dnsResolver = null) =>
        (rule ?? throw new ArgumentNullException(nameof(rule))).SetAsyncValidator(new ActiveUrlValidator<T>(dnsResolver));

    /// <summary>Fails when the string is not a canonical hyphenated UUID (36 characters).</summary>
    public static IRuleBuilderOptions<T, string?> Uuid<T>(this IRuleBuilder<T, string?> rule) =>
        Set(rule, new UuidValidator<T>());

    /// <summary>Fails when the string is not a canonical hyphenated UUID of RFC <paramref name="version"/> (1-8).</summary>
    public static IRuleBuilderOptions<T, string?> Uuid<T>(this IRuleBuilder<T, string?> rule, int version) =>
        Set(rule, new UuidValidator<T>(version));

    /// <summary>Fails when the string is not a canonical 26-character Crockford Base32 ULID.</summary>
    public static IRuleBuilderOptions<T, string?> Ulid<T>(this IRuleBuilder<T, string?> rule) =>
        Set(rule, new UlidValidator<T>());

    /// <summary>Fails when the string is not a valid IPv4 or IPv6 address.</summary>
    public static IRuleBuilderOptions<T, string?> IpAddress<T>(this IRuleBuilder<T, string?> rule) =>
        Set(rule, new IpAddressValidator<T>(null));

    /// <summary>Fails when the string is not a valid IPv4 address.</summary>
    public static IRuleBuilderOptions<T, string?> Ipv4<T>(this IRuleBuilder<T, string?> rule) =>
        Set(rule, new IpAddressValidator<T>(AddressFamily.InterNetwork));

    /// <summary>Fails when the string is not a valid IPv6 address.</summary>
    public static IRuleBuilderOptions<T, string?> Ipv6<T>(this IRuleBuilder<T, string?> rule) =>
        Set(rule, new IpAddressValidator<T>(AddressFamily.InterNetworkV6));

    /// <summary>Fails when the string is empty or contains non-letter characters.</summary>
    public static IRuleBuilderOptions<T, string?> Alpha<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Alpha(asciiOnly: false);

    /// <summary>Fails when the string is empty or contains non-letter characters (ASCII-only when <paramref name="asciiOnly"/> is true).</summary>
    public static IRuleBuilderOptions<T, string?> Alpha<T>(this IRuleBuilder<T, string?> rule, bool asciiOnly) =>
        AddChars(rule, "AlphaValidator", asciiOnly, char.IsAsciiLetter, char.IsLetter);

    /// <summary>Fails when the string is empty or contains characters other than letters and digits.</summary>
    public static IRuleBuilderOptions<T, string?> AlphaNumeric<T>(this IRuleBuilder<T, string?> rule) =>
        rule.AlphaNumeric(asciiOnly: false);

    /// <summary>Fails when the string is empty or contains characters other than letters and digits (ASCII-only when <paramref name="asciiOnly"/> is true).</summary>
    public static IRuleBuilderOptions<T, string?> AlphaNumeric<T>(this IRuleBuilder<T, string?> rule, bool asciiOnly) =>
        AddChars(rule, "AlphaNumericValidator", asciiOnly, char.IsAsciiLetterOrDigit, char.IsLetterOrDigit);

    /// <summary>Fails when the string is empty or contains characters other than letters, digits, dashes, and underscores.</summary>
    public static IRuleBuilderOptions<T, string?> AlphaDash<T>(this IRuleBuilder<T, string?> rule) =>
        rule.AlphaDash(asciiOnly: false);

    /// <summary>Fails when the string is empty or contains characters other than letters, digits, dashes, and underscores (ASCII-only when <paramref name="asciiOnly"/> is true).</summary>
    public static IRuleBuilderOptions<T, string?> AlphaDash<T>(this IRuleBuilder<T, string?> rule, bool asciiOnly) =>
        AddChars(rule, "AlphaDashValidator", asciiOnly,
            static ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_',
            static ch => char.IsLetterOrDigit(ch) || ch is '-' or '_');

    /// <summary>Fails when the string contains non-ASCII characters (Laravel <c>ascii</c>).</summary>
    public static IRuleBuilderOptions<T, string?> Ascii<T>(this IRuleBuilder<T, string?> rule) =>
        AddText(rule, "AsciiValidator", static value => value.All(char.IsAscii));

    /// <summary>Fails when the string contains any uppercase characters.</summary>
    public static IRuleBuilderOptions<T, string?> Lowercase<T>(this IRuleBuilder<T, string?> rule) =>
        AddText(rule, "LowercaseValidator", static value => !value.Any(char.IsUpper));

    /// <summary>Fails when the string contains any lowercase characters.</summary>
    public static IRuleBuilderOptions<T, string?> Uppercase<T>(this IRuleBuilder<T, string?> rule) =>
        AddText(rule, "UppercaseValidator", static value => !value.Any(char.IsLower));

    /// <summary>Fails when the string is not a valid 3, 4, 6, or 8-digit hexadecimal color starting with <c>#</c>.</summary>
    public static IRuleBuilderOptions<T, string?> HexColor<T>(this IRuleBuilder<T, string?> rule) =>
        AddText(rule, "HexColorValidator", IsHexColor);

    /// <summary>Fails when the string is not a valid colon- or hyphen-delimited MAC address.</summary>
    public static IRuleBuilderOptions<T, string?> MacAddress<T>(this IRuleBuilder<T, string?> rule) =>
        AddText(rule, "MacAddressValidator", IsMacAddress);

    /// <summary>Fails when the string is not valid JSON.</summary>
    public static IRuleBuilderOptions<T, string?> Json<T>(this IRuleBuilder<T, string?> rule) =>
        AddText(rule, "JsonValidator", IsValidJson);

    /// <summary>Fails when the string is not a recognized IANA or system timezone identifier.</summary>
    public static IRuleBuilderOptions<T, string?> Timezone<T>(this IRuleBuilder<T, string?> rule) =>
        AddText(rule, "TimezoneValidator", static value => value.Length > 0 && TimeZoneInfo.TryFindSystemTimeZoneById(value, out _));

    /// <summary>Fails when the string does not start with any of <paramref name="prefixes"/>.</summary>
    public static IRuleBuilderOptions<T, string?> StartsWith<T>(this IRuleBuilder<T, string?> rule, params string[] prefixes) =>
        Set(rule, new AffixValidator<T>(prefixes, prefix: true, negated: false));

    /// <summary>Fails when the string starts with any of <paramref name="prefixes"/>.</summary>
    public static IRuleBuilderOptions<T, string?> DoesntStartWith<T>(this IRuleBuilder<T, string?> rule, params string[] prefixes) =>
        Set(rule, new AffixValidator<T>(prefixes, prefix: true, negated: true));

    /// <summary>Fails when the string does not end with any of <paramref name="suffixes"/>.</summary>
    public static IRuleBuilderOptions<T, string?> EndsWith<T>(this IRuleBuilder<T, string?> rule, params string[] suffixes) =>
        Set(rule, new AffixValidator<T>(suffixes, prefix: false, negated: false));

    /// <summary>Fails when the string ends with any of <paramref name="suffixes"/>.</summary>
    public static IRuleBuilderOptions<T, string?> DoesntEndWith<T>(this IRuleBuilder<T, string?> rule, params string[] suffixes) =>
        Set(rule, new AffixValidator<T>(suffixes, prefix: false, negated: true));

    /// <summary>Fails when the string matches the prohibited regular expression <paramref name="pattern"/> (Laravel <c>not_regex</c>).</summary>
    public static IRuleBuilderOptions<T, string?> NotMatches<T>(
        this IRuleBuilder<T, string?> rule,
        string pattern,
        RegexOptions options = RegexOptions.None) =>
        Set(rule, new NotRegexValidator<T>(pattern, options));

    private static IRuleBuilderOptions<T, string?> Set<T>(
        IRuleBuilder<T, string?> rule,
        FluentValidation.Validators.IPropertyValidator<T, string?> validator) =>
        (rule ?? throw new ArgumentNullException(nameof(rule))).SetValidator(validator);

    private static IRuleBuilderOptions<T, string?> AddText<T>(IRuleBuilder<T, string?> rule, string name, Func<string, bool> check) =>
        Set(rule, new StringPredicateValidator<T>(name, check));

    private static IRuleBuilderOptions<T, string?> AddChars<T>(
        IRuleBuilder<T, string?> rule,
        string name,
        bool asciiOnly,
        Func<char, bool> asciiCheck,
        Func<char, bool> unicodeCheck)
    {
        var predicate = asciiOnly ? asciiCheck : unicodeCheck;
        return AddText(rule, name, value => value.Length > 0 && value.All(predicate));
    }

    private static bool IsHexColor(string value)
    {
        if (value.Length is not (4 or 5 or 7 or 9) || value[0] != '#')
            return false;
        for (var i = 1; i < value.Length; i++)
        {
            if (!char.IsAsciiHexDigit(value[i]))
                return false;
        }

        return true;
    }

    private static bool IsMacAddress(string value)
    {
        if (value.Length != 17 || value[2] is not (':' or '-'))
            return false;
        var separator = value[2];
        for (var i = 0; i < 17; i++)
        {
            var isSeparator = (i + 1) % 3 == 0;
            if (isSeparator ? value[i] != separator : !char.IsAsciiHexDigit(value[i]))
                return false;
        }

        return true;
    }

    private static bool IsValidJson(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;
        try
        {
            using var _ = JsonDocument.Parse(value);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
