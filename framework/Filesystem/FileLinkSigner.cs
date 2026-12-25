using Larasharp.Framework.Foundation;
using Larasharp.Framework.Support;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.Filesystem;

/// <summary>Signs the addresses of one disk in one isolation scope, and checks them.</summary>
internal sealed class FileLinkSigner(byte[] key, Func<DateTimeOffset> clock)
{
    private const string ExpiresName = "?expires=";
    private const string SignatureName = "&signature=";

    /// <summary>Derives the key of a disk, which is null for the default one, in an isolation scope.</summary>
    internal static byte[] KeyOf(Secret secret, string? disk, string? isolationScope)
    {
        var key = Convert.FromHexString(secret.Reveal());
        if (disk is not null)
            key = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(disk));
        return IsolationKey.DeriveKey(key, isolationScope);
    }

    /// <summary>Returns the query that makes an address valid for a limited time.</summary>
    internal string CreateQuery(Uri address, TimeSpan ttl)
    {
        var expires = ExpiresName + (clock() + ttl).ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
        return expires + SignatureName + Sign(address.AbsoluteUri + expires);
    }

    internal bool IsValid(Uri url)
    {
        var parts = url.Query.Split(SignatureName, StringSplitOptions.None);
        if (parts.Length != 2 || !parts[0].StartsWith(ExpiresName, StringComparison.Ordinal) ||
            !long.TryParse(parts[0].AsSpan(ExpiresName.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out var deadline) ||
            deadline <= clock().ToUnixTimeMilliseconds())
        {
            return false;
        }

        var expected = Sign(url.GetLeftPart(UriPartial.Path) + parts[0]);
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(parts[1]));
    }

    private string Sign(string resource) => Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(resource)));
}
