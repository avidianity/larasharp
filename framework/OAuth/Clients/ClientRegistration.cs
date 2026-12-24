using Larasharp.Framework.OAuth.Exceptions;
using System.Text.Json;

namespace Larasharp.Framework.OAuth.Clients;

/// <summary>Registers clients that describe themselves at the dynamic registration endpoint.</summary>
internal sealed class ClientRegistration(ClientStore store, OAuthOptions options)
{
    private static readonly string[] AuthenticationMethods = ["none", "client_secret_basic", "client_secret_post"];

    /// <summary>Creates the client and returns it with its authentication method.</summary>
    internal async Task<(CreatedOAuthClient Created, string Method)> RegisterAsync(JsonElement metadata, CancellationToken cancellationToken)
    {
        if (!ClientMetadata.IsObject(metadata))
            throw Invalid("Send the client metadata as a JSON object of valid Unicode text.");
        var redirectUris = ClientMetadata.RedirectUris(metadata)
            ?? throw new OAuthException("invalid_redirect_uri", "Register between 1 and 20 redirect URIs that use HTTPS, or HTTP on a loopback address.");
        var method = metadata.TryGetProperty("token_endpoint_auth_method", out _)
            ? ClientMetadata.Text(metadata, "token_endpoint_auth_method")
            : "client_secret_basic";
        if (method is null || !AuthenticationMethods.Contains(method))
            throw Invalid($"Use one of the authentication methods {string.Join(", ", AuthenticationMethods)}.");
        var responseTypes = ClientMetadata.Strings(metadata, "response_types", ["code"]);
        if (responseTypes is not ["code"])
            throw Invalid("Only the code response type is supported.");
        var draft = new NewOAuthClient(ClientMetadata.Name(metadata) ?? throw Invalid("The client_name field is missing or invalid."))
        {
            IsConfidential = method != "none",
            RedirectUris = redirectUris,
            GrantTypes = ReadGrantTypes(metadata),
            Scopes = ReadScopes(metadata),
        };
        return (await store.InsertAsync(draft, isSelfRegistered: true, cancellationToken).ConfigureAwait(false), method);
    }

    private static string[] ReadGrantTypes(JsonElement metadata)
    {
        var types = ClientMetadata.Strings(metadata, "grant_types", [OAuthGrantTypes.AuthorizationCode]);
        return types?.Contains(OAuthGrantTypes.AuthorizationCode) == true
            && Array.TrueForAll(types, type => type is OAuthGrantTypes.AuthorizationCode or OAuthGrantTypes.RefreshToken)
                ? types
                : throw Invalid("Register the authorization_code grant type, with or without refresh_token.");
    }

    private string[] ReadScopes(JsonElement metadata)
    {
        var allowed = options.SelfRegisteredScopes ?? [.. options.Scopes.Select(scope => scope.Name)];
        if (!metadata.TryGetProperty("scope", out _))
            return [.. allowed];
        var requested = ClientMetadata.Text(metadata, "scope") ?? throw Invalid("Send the scope field as a string.");
        return [.. ScopeList.Parse(requested).Intersect(allowed, StringComparer.Ordinal)];
    }

    private static OAuthException Invalid(string description) => new("invalid_client_metadata", description);
}
