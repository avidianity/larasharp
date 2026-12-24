using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.OAuth.Tokens;

/// <summary>Checks proof keys for code exchange with the S256 method.</summary>
internal static class Pkce
{
    internal const string Method = "S256";

    internal static bool IsChallenge(string? value) =>
        value is { Length: 43 } && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    internal static bool IsVerifier(string? value) =>
        value is { Length: >= 43 and <= 128 }
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '.' or '_' or '~');

    internal static bool Verify(string verifier, string challenge)
    {
        var computed = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(computed), Encoding.ASCII.GetBytes(challenge));
    }
}
