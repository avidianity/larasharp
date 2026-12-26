using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;
using System.Text.RegularExpressions;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>The address of the web processes of a cell, which the routers use.</summary>
internal static partial class CellAddress
{
    /// <summary>
    /// Returns the only form that the tables get: a lowercase host, and no usual port or slash at the end.
    /// The message for a wrong address does not repeat it, because it can have a password.
    /// </summary>
    /// <exception cref="TenancyException">A router cannot use the address.</exception>
    internal static string Normalize(string url)
    {
        var isAddress = Uri.TryCreate(url, UriKind.Absolute, out var address)
            && (address.Scheme == Uri.UriSchemeHttp || address.Scheme == Uri.UriSchemeHttps)
            && address.UserInfo.Length == 0
            && !UnsafeInUrl().IsMatch(url);
        if (!isAddress)
            throw new TenancyException("The address of a cell looks like http://cell-a.internal:8080. It has no login, query, fragment or space.");
        return Shorten(address!);
    }

    /// <summary>Compares two addresses. A row can have another form, because an older control tool or a person wrote it.</summary>
    internal static bool IsSame(string? url, string? other) => string.Equals(Simplify(url), Simplify(other), StringComparison.Ordinal);

    /// <summary>Explains why a cell cannot have an address that another one uses, or returns null.</summary>
    internal static string? FindOwner(IEnumerable<CellRow> cells, Guid id, string url) =>
        cells.FirstOrDefault(other => other.Id != id && other.Status != CellStatus.Retired && IsSame(other.ApiUrl, url)) is { } owner
            ? $"The address {url} belongs to cell '{owner.Name}'."
            : null;

    private static string? Simplify(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var address) ? Shorten(address) : url;

    private static string Shorten(Uri address) => address.AbsoluteUri.TrimEnd('/');

    [GeneratedRegex(@"[\s\p{C}?#]")]
    private static partial Regex UnsafeInUrl();
}
