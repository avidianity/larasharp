using FluentValidation;
using Larasharp.Framework.Validation.Validators;
using System.Net.Sockets;

namespace Larasharp.Framework.Validation;

/// <summary>Laravel-style string format and character-class validation rules.</summary>
public static class FormatRules
{
    /// <summary>Fails when the string is not an absolute HTTP or HTTPS URL.</summary>
    public static IRuleBuilderOptions<T, string?> Url<T>(this IRuleBuilder<T, string?> rule, bool requireHttps = false) =>
        (rule ?? throw new ArgumentNullException(nameof(rule))).SetValidator(new UrlValidator<T>(requireHttps));

    /// <summary>Fails when the string is not a canonical hyphenated UUID (36 characters).</summary>
    public static IRuleBuilderOptions<T, string?> Uuid<T>(this IRuleBuilder<T, string?> rule) =>
        (rule ?? throw new ArgumentNullException(nameof(rule))).SetValidator(new UuidValidator<T>());

    /// <summary>Fails when the string is not a canonical 26-character Crockford Base32 ULID.</summary>
    public static IRuleBuilderOptions<T, string?> Ulid<T>(this IRuleBuilder<T, string?> rule) =>
        (rule ?? throw new ArgumentNullException(nameof(rule))).SetValidator(new UlidValidator<T>());

    /// <summary>Fails when the string is not a valid IPv4 or IPv6 address.</summary>
    public static IRuleBuilderOptions<T, string?> IpAddress<T>(this IRuleBuilder<T, string?> rule) =>
        (rule ?? throw new ArgumentNullException(nameof(rule))).SetValidator(new IpAddressValidator<T>(null));

    /// <summary>Fails when the string is not a valid IPv4 address.</summary>
    public static IRuleBuilderOptions<T, string?> Ipv4<T>(this IRuleBuilder<T, string?> rule) =>
        (rule ?? throw new ArgumentNullException(nameof(rule))).SetValidator(new IpAddressValidator<T>(AddressFamily.InterNetwork));

    /// <summary>Fails when the string is not a valid IPv6 address.</summary>
    public static IRuleBuilderOptions<T, string?> Ipv6<T>(this IRuleBuilder<T, string?> rule) =>
        (rule ?? throw new ArgumentNullException(nameof(rule))).SetValidator(new IpAddressValidator<T>(AddressFamily.InterNetworkV6));

    /// <summary>Fails when the string is empty or contains non-letter characters.</summary>
    public static IRuleBuilderOptions<T, string?> Alpha<T>(this IRuleBuilder<T, string?> rule) =>
        (rule ?? throw new ArgumentNullException(nameof(rule)))
            .SetValidator(new StringPredicateValidator<T>("AlphaValidator", static value => value.Length > 0 && value.All(char.IsLetter)));

    /// <summary>Fails when the string is empty or contains characters other than letters and digits.</summary>
    public static IRuleBuilderOptions<T, string?> AlphaNumeric<T>(this IRuleBuilder<T, string?> rule) =>
        (rule ?? throw new ArgumentNullException(nameof(rule)))
            .SetValidator(new StringPredicateValidator<T>("AlphaNumericValidator", static value => value.Length > 0 && value.All(char.IsLetterOrDigit)));

    /// <summary>Fails when the string is empty or contains characters other than letters, digits, dashes, and underscores.</summary>
    public static IRuleBuilderOptions<T, string?> AlphaDash<T>(this IRuleBuilder<T, string?> rule) =>
        (rule ?? throw new ArgumentNullException(nameof(rule)))
            .SetValidator(new StringPredicateValidator<T>("AlphaDashValidator",
                static value => value.Length > 0 && value.All(static ch => char.IsLetterOrDigit(ch) || ch is '-' or '_')));

    /// <summary>Fails when the string contains any uppercase characters.</summary>
    public static IRuleBuilderOptions<T, string?> Lowercase<T>(this IRuleBuilder<T, string?> rule) =>
        (rule ?? throw new ArgumentNullException(nameof(rule)))
            .SetValidator(new StringPredicateValidator<T>("LowercaseValidator",
                static value => !value.Any(char.IsUpper)));

    /// <summary>Fails when the string contains any lowercase characters.</summary>
    public static IRuleBuilderOptions<T, string?> Uppercase<T>(this IRuleBuilder<T, string?> rule) =>
        (rule ?? throw new ArgumentNullException(nameof(rule)))
            .SetValidator(new StringPredicateValidator<T>("UppercaseValidator",
                static value => !value.Any(char.IsLower)));
}
