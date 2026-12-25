using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.Redis;

/// <summary>Computes and reads the SHA-1 digests that <c>EVALSHA</c> uses to find a script.</summary>
internal static class RedisScriptDigest
{
    [SuppressMessage("Security", "CA5350:Do Not Use Weak Cryptographic Algorithms",
        Justification = "Redis EVALSHA requires SHA-1 script digests.")]
    internal static string Compute(string script) =>
        Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(script)));

    internal static byte[] Parse(string sha1)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sha1);
        if (sha1.Length != 40)
            throw new ArgumentException("SHA-1 hash must be a 40-character hexadecimal string.", nameof(sha1));
        try
        {
            return Convert.FromHexString(sha1);
        }
        catch (FormatException ex)
        {
            throw new ArgumentException("SHA-1 hash must be a 40-character hexadecimal string.", nameof(sha1), ex);
        }
    }
}
