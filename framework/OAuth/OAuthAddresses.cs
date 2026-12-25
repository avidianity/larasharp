using Larasharp.Framework.Authentication;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.OAuth;

/// <summary>Gives the public addresses of the authorization server.</summary>
/// <remarks>In an application with isolation scopes, each scope is its own authorization server on its own host.</remarks>
internal sealed class OAuthAddresses(OAuthOptions options, IScopedApplication? application = null)
{
    /// <summary>Gets whether the current scope has a host. Without one it is no authorization server, and no token is for it.</summary>
    internal bool IsServer => application is null or { HasHost: true };

    internal string Issuer => application is null ? options.Issuer : Apply(options.Issuer);

    /// <summary>Gets the consent page. Its cookie belongs to one host, so the page is on the host of the scope.</summary>
    internal Uri ConsentUrl => application?.Apply(options.ConsentUrl!, isOwn: true) ?? options.ConsentUrl!;

    /// <summary>Gets the audience of clients that name no resource.</summary>
    internal OAuthResource DefaultResource => Apply(options.Resources[0]);

    internal string Url(string endpoint) => $"{Issuer}{options.Path}/{endpoint}";

    /// <summary>Finds the local resource of a request.</summary>
    internal OAuthResource? ResourceFor(AuthRequest request) =>
        IsServer && options.ResourceFor(request) is { } resource ? Apply(resource) : null;

    internal OAuthResource? FindResource(string? uri) =>
        OAuthResource.Canonicalize(uri) is { } identifier
            ? options.Resources.Select(Apply).FirstOrDefault(resource => string.Equals(resource.Identifier, identifier, StringComparison.Ordinal))
            : null;

    /// <summary>
    /// Tells whether a stored resource had a host that the scope no longer uses.
    /// Its tokens would be refused everywhere, so the client must ask for a new approval.
    /// </summary>
    internal bool IsAbandoned(string resource) => application is not null && FindResource(resource) is null;

    private OAuthResource Apply(OAuthResource resource) =>
        application is null || !resource.IsLocal
            ? resource
            : resource with
            {
                Identifier = Apply(resource.Identifier),
                MetadataUrl = resource.MetadataUrl is { } metadata ? application.Apply(metadata, isOwn: true) : null,
            };

    private string Apply(string url) => application!.Apply(new Uri(url), isOwn: true).AbsoluteUri.TrimEnd('/');
}
