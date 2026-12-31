using System.Text.RegularExpressions;

namespace Larasharp.Framework.OAuth.Clients;

/// <summary>Validates redirect URIs and compares them character by character, except for the port of a loopback address.</summary>
internal static partial class RedirectUri
{
    private const int MaxLength = 2048;

    /// <summary>Accepts HTTPS, plain HTTP on loopback, and optionally a private-use scheme in reverse domain notation.</summary>
    internal static bool IsAllowed(string? value, bool allowPrivateScheme)
    {
        if (value is not { Length: > 0 and <= MaxLength }
            || value.Any(character => character is <= ' ' or >= '\u007f' or '#' or '\\')
            || !Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || uri.UserInfo.Length > 0)
        {
            return false;
        }

        return uri.Scheme switch
        {
            "https" => value.StartsWith("https://", StringComparison.Ordinal) && uri.Host.Length > 0,
            "http" => IsLoopback(value),
            _ => allowPrivateScheme && uri.Scheme.Contains('.', StringComparison.Ordinal),
        };
    }

    internal static bool IsLoopback(string value) => Loopback().IsMatch(value);

    internal static string EncodeStored(string redirectUri, bool supplied) =>
        supplied ? redirectUri : " " + redirectUri;

    internal static (string RedirectUri, bool Supplied) DecodeStored(string stored) =>
        stored.StartsWith(' ', StringComparison.Ordinal) ? (stored[1..], false) : (stored, true);

    internal static bool Matches(string registered, string requested)
    {
        if (string.Equals(registered, requested, StringComparison.Ordinal))
            return true;
        var expected = Loopback().Match(registered);
        var actual = Loopback().Match(requested);
        return expected.Success && actual.Success && Uri.TryCreate(requested, UriKind.Absolute, out _)
            && expected.Groups["host"].ValueSpan.SequenceEqual(actual.Groups["host"].ValueSpan)
            && expected.Groups["rest"].ValueSpan.SequenceEqual(actual.Groups["rest"].ValueSpan);
    }

    [GeneratedRegex(@"\Ahttp://(?<host>127\.0\.0\.1|\[::1\]|localhost)(:[0-9]{1,5})?(?<rest>([/?][^#\\\s]*)?)\z", RegexOptions.ExplicitCapture | RegexOptions.NonBacktracking)]
    private static partial Regex Loopback();
}
