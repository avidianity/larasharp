using Larasharp.Framework.Tenancy.Exceptions;
using System.Text.RegularExpressions;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>The address of the web processes of a cell, which the routers use.</summary>
internal static partial class CellAddress
{
    /// <summary>Refuses an address that a router cannot use. The message does not repeat it, because it can have a password.</summary>
    /// <exception cref="TenancyException">The address is wrong.</exception>
    internal static void Check(string url)
    {
        var isAddress = Uri.TryCreate(url, UriKind.Absolute, out var address)
            && (address.Scheme == Uri.UriSchemeHttp || address.Scheme == Uri.UriSchemeHttps)
            && address.UserInfo.Length == 0
            && !UnsafeInUrl().IsMatch(url);
        if (!isAddress)
            throw new TenancyException("The address of a cell looks like http://cell-a.internal:8080. It has no login, query, fragment or space.");
    }

    [GeneratedRegex(@"[\s\p{C}?#]")]
    private static partial Regex UnsafeInUrl();
}
