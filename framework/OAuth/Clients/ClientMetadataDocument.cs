using System.Text.Json;

namespace Larasharp.Framework.OAuth.Clients;

/// <summary>Turns a client metadata document into a public client.</summary>
internal static class ClientMetadataDocument
{
    internal static OAuthClient? Parse(string url, ReadOnlyMemory<byte> json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object ? Read(url, document.RootElement) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Describes a client whose document was already checked when the user approved it.</summary>
    internal static OAuthClient Known(string url) => new(url, url)
    {
        GrantTypes = [OAuthGrantTypes.AuthorizationCode, OAuthGrantTypes.RefreshToken],
        IsSelfRegistered = true,
    };

    private static OAuthClient? Read(string url, JsonElement document)
    {
        if (ClientMetadata.Text(document, "client_id") != url
            || document.TryGetProperty("client_secret", out _)
            || document.TryGetProperty("client_secret_expires_at", out _)
            || (document.TryGetProperty("token_endpoint_auth_method", out _)
                && ClientMetadata.Text(document, "token_endpoint_auth_method") != "none"))
        {
            return null;
        }

        var name = ClientMetadata.Name(document);
        var redirectUris = ClientMetadata.RedirectUris(document);
        var grantTypes = ClientMetadata.Strings(document, "grant_types", [OAuthGrantTypes.AuthorizationCode]);
        var responseTypes = ClientMetadata.Strings(document, "response_types", ["code"]);
        if (name is null || redirectUris is null || responseTypes?.Contains("code") != true
            || grantTypes?.Contains(OAuthGrantTypes.AuthorizationCode) != true)
        {
            return null;
        }

        var known = Known(url);
        return known with { Name = name, RedirectUris = redirectUris, GrantTypes = [.. known.GrantTypes.Intersect(grantTypes)] };
    }
}
