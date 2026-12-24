using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.OAuth;

/// <summary>Creates random 256-bit credentials and the hashes that the database stores in their place.</summary>
internal static class OpaqueToken
{
    internal static string Create() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    internal static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    internal static bool Matches(string token, string hash) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash(token)), Encoding.ASCII.GetBytes(hash));
}
