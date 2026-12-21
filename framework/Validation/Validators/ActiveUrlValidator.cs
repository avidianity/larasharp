using FluentValidation;
using FluentValidation.Validators;
using System.Net;
using System.Net.Sockets;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Validates that a URL is valid and its host resolves via DNS (Laravel <c>active_url</c>).</summary>
internal sealed class ActiveUrlValidator<T>(Func<string, CancellationToken, Task<bool>>? resolver) : AsyncPropertyValidator<T, string?>
{
    public override string Name => "ActiveUrlValidator";

    public override async Task<bool> IsValidAsync(ValidationContext<T> context, string? value, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null)
        {
            return true;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || string.IsNullOrWhiteSpace(uri.Host)
            || (!uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                && !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        return resolver is not null
            ? await resolver(uri.Host, cancellation).ConfigureAwait(false)
            : await ResolveDnsAsync(uri.Host, cancellation).ConfigureAwait(false);
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);

    private static async Task<bool> ResolveDnsAsync(string host, CancellationToken cancellation)
    {
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host, cancellation).ConfigureAwait(false);
            return addresses.Length > 0;
        }
        catch (SocketException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
