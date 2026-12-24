using Larasharp.Framework.OAuth.Tokens;

namespace Larasharp.Framework.OAuth.Endpoints;

/// <summary>Publishes what clients and resource servers need to use this authorization server.</summary>
internal static class DiscoveryEndpoints
{
    private const string CacheControl = "public, max-age=300";

    internal static Task MetadataAsync(HttpContext context)
    {
        var options = context.RequestServices.GetRequiredService<OAuthOptions>();
        context.Response.Headers.CacheControl = CacheControl;
        return OAuthResponse.WriteAsync(context, StatusCodes.Status200OK, json =>
        {
            json.WriteString("issuer", options.Issuer);
            json.WriteString("authorization_endpoint", options.Url("authorize"));
            json.WriteString("token_endpoint", options.Url("token"));
            json.WriteString("revocation_endpoint", options.Url("revoke"));
            json.WriteString("introspection_endpoint", options.Url("introspect"));
            json.WriteString("jwks_uri", options.Url("jwks"));
            if (options.DynamicClientRegistration)
                json.WriteString("registration_endpoint", options.Url("register"));
            json.WriteStrings("scopes_supported", options.Scopes.Select(scope => scope.Name));
            json.WriteStrings("response_types_supported", ["code"]);
            json.WriteStrings("response_modes_supported", ["query"]);
            json.WriteStrings("grant_types_supported", OAuthGrantTypes.All);
            json.WriteStrings("token_endpoint_auth_methods_supported", ["none", "client_secret_basic", "client_secret_post"]);
            json.WriteStrings("revocation_endpoint_auth_methods_supported", ["none", "client_secret_basic", "client_secret_post"]);
            json.WriteStrings("introspection_endpoint_auth_methods_supported", ["client_secret_basic", "client_secret_post"]);
            json.WriteStrings("code_challenge_methods_supported", [Pkce.Method]);
            json.WriteBoolean("authorization_response_iss_parameter_supported", true);
            json.WriteBoolean("client_id_metadata_document_supported", options.ClientIdMetadataDocuments);
        });
    }

    internal static Task KeysAsync(HttpContext context)
    {
        var keys = context.RequestServices.GetRequiredService<SigningKeys>();
        context.Response.Headers.CacheControl = CacheControl;
        return OAuthResponse.WriteAsync(context, StatusCodes.Status200OK, json =>
        {
            json.WriteStartArray("keys");
            foreach (var key in keys.All)
            {
                json.WriteStartObject();
                foreach (var (name, value) in SigningKeys.PublicMembers(key))
                    json.WriteString(name, value);
                json.WriteString("kid", key.KeyId);
                json.WriteString("alg", keys.Algorithm.ToString());
                json.WriteString("use", "sig");
                json.WriteEndObject();
            }

            json.WriteEndArray();
        });
    }
}
