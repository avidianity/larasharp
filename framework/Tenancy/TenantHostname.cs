using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Larasharp.Framework.Tenancy;

/// <summary>Converts hostnames to the one form that is stored and compared: lowercase punycode without port or trailing dot.</summary>
internal static partial class TenantHostname
{
    private const int MaxLength = 253;
    private static readonly IdnMapping Idn = new();

    /// <summary>Normalizes a host, which may have a port, or returns null when it is not a hostname.</summary>
    [SuppressMessage("Globalization", "CA1308:Normalize strings to uppercase", Justification = "Hostnames are stored and compared in lowercase.")]
    internal static string? TryNormalize(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxLength + ":65535.".Length)
            return null;
        var host = new HostString(value).Host;
        if (host is [.., '.'])
            host = host[..^1];
        try
        {
            var ascii = Idn.GetAscii(host.ToLowerInvariant());
            return ascii.Length <= MaxLength && Pattern().IsMatch(ascii) ? ascii : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    internal static string Normalize(string value) =>
        TryNormalize(value) ?? throw new ArgumentException($"'{value}' is not a valid hostname.", nameof(value));

    [GeneratedRegex(@"^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?(\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)*\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
