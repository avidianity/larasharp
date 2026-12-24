using Larasharp.Framework.Foundation;
using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.Http.Cookies;

/// <summary>Binds an encrypted cookie to its name and to the isolation scope that set it.</summary>
internal static class CookieValuePrefix
{
    private const int HexPrefixLength = 64;
    private const string VersionSuffix = "|v1";

    internal static string Create(string cookieName, ReadOnlySpan<byte> key, string? isolationScope = null)
    {
        var input = Encoding.UTF8.GetBytes(IsolationKey.Scope(cookieName, isolationScope) + VersionSuffix);
        Span<byte> hash = stackalloc byte[HMACSHA256.HashSizeInBytes];
        HMACSHA256.HashData(key, input, hash);
        return Convert.ToHexStringLower(hash) + "|";
    }

    internal static bool TryStrip(
        string cookieName,
        string decrypted,
        IReadOnlyList<ReadOnlyMemory<byte>> keys,
        out string value,
        string? isolationScope = null)
    {
        value = string.Empty;
        if (decrypted.Length <= HexPrefixLength || decrypted[HexPrefixLength] != '|')
            return false;

        var provided = Encoding.UTF8.GetBytes(decrypted[..HexPrefixLength]);
        var input = Encoding.UTF8.GetBytes(IsolationKey.Scope(cookieName, isolationScope) + VersionSuffix);
        Span<byte> hash = stackalloc byte[HMACSHA256.HashSizeInBytes];

        foreach (var candidateKey in keys)
        {
            HMACSHA256.HashData(candidateKey.Span, input, hash);
            var expected = Encoding.UTF8.GetBytes(Convert.ToHexStringLower(hash));
            if (CryptographicOperations.FixedTimeEquals(provided, expected))
            {
                value = decrypted[(HexPrefixLength + 1)..];
                return true;
            }
        }

        return false;
    }
}
