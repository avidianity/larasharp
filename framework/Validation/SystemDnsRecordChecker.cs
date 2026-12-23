using Larasharp.Framework.Validation.Contracts;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Larasharp.Framework.Validation;

/// <summary>Default <see cref="IDnsRecordChecker"/> backed by <see cref="Dns.GetHostEntryAsync(string, CancellationToken)"/>.</summary>
public sealed class SystemDnsRecordChecker : IDnsRecordChecker
{
    private static readonly IdnMapping Idn = new();

    public async ValueTask<bool> HasValidMailHostAsync(string domain, CancellationToken cancellationToken = default)
    {
        if (!TryNormalizeDomain(domain, out var asciiDomain))
        {
            return false;
        }

        try
        {
            var entry = await Dns.GetHostEntryAsync(asciiDomain, cancellationToken).ConfigureAwait(false);
            return entry.AddressList.Length > 0 || !string.IsNullOrWhiteSpace(entry.HostName);
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            return false;
        }
    }

    internal static bool TryNormalizeDomain(string? domain, out string asciiDomain)
    {
        asciiDomain = string.Empty;
        if (string.IsNullOrWhiteSpace(domain))
        {
            return false;
        }

        var trimmed = domain.Trim();
        if (trimmed.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || IPAddress.TryParse(trimmed, out _)
            || !trimmed.Contains('.', StringComparison.Ordinal))
        {
            return false;
        }

        if (!TryToAscii(trimmed, out var ascii) || !IsValidHostname(ascii) || IPAddress.TryParse(ascii, out _))
        {
            return false;
        }

        asciiDomain = ascii;
        return true;
    }

    private static bool TryToAscii(string domain, out string ascii)
    {
        try
        {
            ascii = Idn.GetAscii(domain);
            return ascii.Length is > 0 and <= 253;
        }
        catch (ArgumentException)
        {
            ascii = string.Empty;
            return false;
        }
    }

    private static bool IsValidHostname(string host)
    {
        if (host.StartsWith('.', StringComparison.Ordinal) || host.EndsWith('.', StringComparison.Ordinal) || host.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        var labels = host.Split('.');
        if (labels.Length < 2)
        {
            return false;
        }

        foreach (var label in labels)
        {
            if (!IsValidLabel(label))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidLabel(string label)
    {
        if (label.Length is 0 or > 63 || label[0] == '-' || label[^1] == '-')
        {
            return false;
        }

        foreach (var ch in label)
        {
            if (!char.IsAsciiLetterOrDigit(ch) && ch != '-')
            {
                return false;
            }
        }

        return true;
    }
}
