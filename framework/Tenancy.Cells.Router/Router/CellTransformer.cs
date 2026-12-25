using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Net.Http.Headers;
using Yarp.ReverseProxy.Forwarder;

namespace Larasharp.Framework.Tenancy.Router;

/// <summary>Keeps the host and the exact address of a request, and tells the cell who sent it.</summary>
internal sealed class CellTransformer(RouterSettings settings) : HttpTransformer
{
    /// <summary>The one header that every request to a cell has exactly once.</summary>
    internal const string Scheme = Prefix + "Proto";
    private const string Prefix = "X-Forwarded-";

    public override async ValueTask TransformRequestAsync(
        HttpContext httpContext, HttpRequestMessage proxyRequest, string destinationPrefix, CancellationToken cancellationToken)
    {
        await base.TransformRequestAsync(httpContext, proxyRequest, destinationPrefix, cancellationToken).ConfigureAwait(false);
        var request = httpContext.Request;
        RemoveNamed(proxyRequest, request.Headers.GetCommaSeparatedValues(HeaderNames.Connection));
        proxyRequest.Headers.Host = request.Host.Value;
        // The parsed path has lost how the client escaped it, so the cell gets the original text.
        if (httpContext.Features.GetRequiredFeature<IHttpRequestFeature>().RawTarget is var target && FindAddress(target) is { } address)
            proxyRequest.RequestUri = new Uri(destinationPrefix + address, new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true });

        var client = AddressOf(httpContext.Connection.RemoteIpAddress);
        if (client is null || !settings.Proxies.Any(network => network.Contains(client)))
            Remove(proxyRequest.Headers, static name => name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) || name.Equals("Forwarded", StringComparison.OrdinalIgnoreCase));
        AddMissing(proxyRequest, Prefix + "For", client?.ToString());
        AddMissing(proxyRequest, Scheme, request.Scheme);
        AddMissing(proxyRequest, Prefix + "Host", request.Host.Value);
    }

    /// <summary>A server that listens on IPv6 sees an IPv4 address in its long form.</summary>
    private static IPAddress? AddressOf(IPAddress? address) => address is { IsIPv4MappedToIPv6: true } ? address.MapToIPv4() : address;

    /// <summary>Finds the path and the query as the client wrote them, also behind a host as in <c>GET http://host/path</c>, or null for <c>*</c>.</summary>
    private static string? FindAddress(string target)
    {
        if (target is ['/', ..])
            return target;
        var scheme = target.IndexOf(Uri.SchemeDelimiter, StringComparison.Ordinal);
        if (scheme < 0)
            return null;
        var rest = target[(scheme + Uri.SchemeDelimiter.Length)..];
        var start = rest.AsSpan().IndexOfAny('/', '?');
        return start < 0 ? "/" : rest[start] == '/' ? rest[start..] : "/" + rest[start..];
    }

    /// <summary>Removes the headers that the client sent only to the next server. The forwarder itself writes <c>Upgrade</c> for a socket.</summary>
    private static void RemoveNamed(HttpRequestMessage request, string[] names)
    {
        if (names.Length == 0)
            return;
        Remove(request.Headers, IsNamed);
        if (request.Content is { } content)
            Remove(content.Headers, IsNamed);

        bool IsNamed(string name) => names.Contains(name, StringComparer.OrdinalIgnoreCase) && !name.Equals(HeaderNames.Upgrade, StringComparison.OrdinalIgnoreCase);
    }

    private static void Remove(HttpHeaders headers, Predicate<string> condition)
    {
        foreach (var name in headers.NonValidated.Select(static header => header.Key).Where(name => condition(name)).ToArray())
            headers.Remove(name);
    }

    private static void AddMissing(HttpRequestMessage request, string name, string? value)
    {
        if (!request.Headers.NonValidated.Contains(name))
            request.Headers.TryAddWithoutValidation(name, value);
    }
}
