using Larasharp.Framework.OAuth.Clients;
using Larasharp.Framework.OAuth.Exceptions;
using Larasharp.Framework.OAuth.Tokens;

namespace Larasharp.Framework.OAuth.Consent;

/// <summary>Validates authorization requests and stores them until the user decides.</summary>
internal sealed class AuthorizationRequests(
    ClientResolver clients, PendingRequestStore requests, OAuthOptions options, OAuthAddresses addresses, TimeProvider time)
{
    private const int MaxStateLength = 2048;

    /// <summary>Returns the URL to send the browser to: the consent page, or the client with an error.</summary>
    /// <exception cref="OAuthException">The client or its redirect URI cannot be trusted, so the browser must stay here.</exception>
    internal async Task<string> BeginAsync(
        OAuthParameters parameters, string caller, Func<string> browser, CancellationToken cancellationToken)
    {
        var clientId = parameters.Required("client_id");
        var client = await clients.DescribeAsync(clientId, caller, cancellationToken).ConfigureAwait(false)
            ?? throw new OAuthException("invalid_client", "The client is unknown, revoked, or its metadata document is not valid.");
        var requestedRedirectUri = parameters.Optional("redirect_uri");
        var redirectUri = ResolveRedirectUri(client, requestedRedirectUri);
        try
        {
            var request = Validate(client, redirectUri, requestedRedirectUri is not null, parameters);
            var id = await requests.AddAsync(request, browser(), cancellationToken).ConfigureAwait(false);
            return WebAddress.AddQuery(addresses.ConsentUrl.AbsoluteUri, ("request", id));
        }
        catch (OAuthException error) when (!client.IsSelfRegistered)
        {
            return WebAddress.AddQuery(redirectUri,
                ("error", error.Error), ("error_description", error.Message), ("state", StateOf(parameters)), ("iss", addresses.Issuer));
        }
    }

    private static string ResolveRedirectUri(OAuthClient client, string? requested)
    {
        if (requested is null && client.RedirectUris is [var only])
            return only;
        return requested is not null && client.RedirectUris.Any(registered => RedirectUri.Matches(registered, requested))
            ? requested
            : throw OAuthException.InvalidRequest("The redirect_uri parameter does not match a registered redirect URI.");
    }

    private PendingRequest Validate(OAuthClient client, string redirectUri, bool redirectUriSupplied, OAuthParameters parameters)
    {
        if (!client.Allows(OAuthGrantTypes.AuthorizationCode))
            throw OAuthException.UnauthorizedClient();
        if (parameters.Required("response_type") != "code")
            throw new OAuthException("unsupported_response_type", "Only the code response type is supported.");
        if (parameters.Optional("response_mode") is not (null or "query"))
            throw OAuthException.InvalidRequest("Only the query response mode is supported.");
        var challenge = parameters.Required("code_challenge");
        if (parameters.Optional("code_challenge_method") != Pkce.Method || !Pkce.IsChallenge(challenge))
            throw OAuthException.InvalidRequest("Send an S256 code_challenge and set code_challenge_method to S256.");
        var state = parameters.Optional("state");
        if (state?.Length > MaxStateLength)
            throw OAuthException.InvalidRequest("The state parameter is too long.");
        var resource = parameters.Optional("resource") is { } requested ? addresses.FindResource(requested) : addresses.DefaultResource;
        return new PendingRequest(
            client.Id,
            client.Name,
            redirectUri,
            redirectUriSupplied,
            clients.RequestedScopes(client, parameters.Optional("scope")),
            state,
            challenge,
            (resource ?? throw OAuthException.InvalidTarget()).Identifier,
            client.Allows(OAuthGrantTypes.RefreshToken),
            time.GetUtcNow() + options.RequestLifetime);
    }

    private static string? StateOf(OAuthParameters parameters)
    {
        try
        {
            return parameters.Optional("state") is { Length: <= MaxStateLength } state ? state : null;
        }
        catch (OAuthException)
        {
            return null;
        }
    }
}
