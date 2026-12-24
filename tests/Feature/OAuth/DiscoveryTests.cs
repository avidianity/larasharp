using Larasharp.Framework.OAuth.Tokens;
using Larasharp.Tests.Support.OAuth;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Feature.OAuth;

public sealed class DiscoveryTests
{
    [Fact]
    public async Task MetadataDescribesTheServer()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        var response = await app.Http.GetAsync("/.well-known/oauth-authorization-server", OAuthTestApp.Token);
        response.AssertOk().AssertExactJson(JsonNode.Parse("""
            {
              "issuer": "https://auth.example.com",
              "authorization_endpoint": "https://auth.example.com/oauth/authorize",
              "token_endpoint": "https://auth.example.com/oauth/token",
              "revocation_endpoint": "https://auth.example.com/oauth/revoke",
              "introspection_endpoint": "https://auth.example.com/oauth/introspect",
              "jwks_uri": "https://auth.example.com/oauth/jwks",
              "scopes_supported": ["orders:read", "orders:write"],
              "response_types_supported": ["code"],
              "response_modes_supported": ["query"],
              "grant_types_supported": ["authorization_code", "refresh_token", "client_credentials"],
              "token_endpoint_auth_methods_supported": ["none", "client_secret_basic", "client_secret_post"],
              "revocation_endpoint_auth_methods_supported": ["none", "client_secret_basic", "client_secret_post"],
              "introspection_endpoint_auth_methods_supported": ["client_secret_basic", "client_secret_post"],
              "code_challenge_methods_supported": ["S256"],
              "authorization_response_iss_parameter_supported": true,
              "client_id_metadata_document_supported": true
            }
            """)!);
    }

    [Fact]
    public async Task IssuerWithAPathAndRegistrationChangeTheMetadata()
    {
        var app = await OAuthTestApp.StartAsync(options =>
        {
            options.DynamicClientRegistration = true;
            options.ClientIdMetadataDocuments = false;
            options.Issuer = "https://example.com/tenant";
        });
        await using var appLifetime = app.ConfigureAwait(true);
        (await app.Http.GetAsync("/.well-known/oauth-authorization-server/tenant", OAuthTestApp.Token)).AssertOk()
            .AssertJsonPath("issuer", "https://example.com/tenant")
            .AssertJsonPath("registration_endpoint", "https://example.com/tenant/oauth/register")
            .AssertJsonPath("client_id_metadata_document_supported", false);
        (await app.Http.GetAsync("/.well-known/oauth-authorization-server", OAuthTestApp.Token)).AssertNotFound();
    }

    [Fact]
    public async Task ClientThatRequestsEveryAdvertisedScopeIsAccepted()
    {
        const string ClientUrl = "https://client.example.com/oauth/client.json";
        var app = await OAuthTestApp.StartAsync(options => options.SelfRegisteredScopes = ["orders:read"]);
        await using var appLifetime = app.ConfigureAwait(true);
        app.Metadata.Documents[ClientUrl] =
            $$"""{"client_id":"{{ClientUrl}}","client_name":"Agent","redirect_uris":["{{OAuthBrowser.Callback}}"]}""";
        var response = (await app.Http.GetAsync("/.well-known/oauth-authorization-server", OAuthTestApp.Token)).AssertOk();
        using var document = JsonDocument.Parse(response.Body);
        var scopes = document.RootElement.GetProperty("scopes_supported").EnumerateArray().Select(scope => scope.GetString());
        var browser = new OAuthBrowser(app);
        await browser.BeginAsync(browser.Request(ClientUrl, string.Join(' ', scopes)));
    }

    [Fact]
    public async Task ScopesOfOtherClientsAreAdvertisedWithoutSelfRegistration()
    {
        var app = await OAuthTestApp.StartAsync(options =>
        {
            options.ClientIdMetadataDocuments = false;
            options.SelfRegisteredScopes = ["orders:read"];
        });
        await using var appLifetime = app.ConfigureAwait(true);
        (await app.Http.GetAsync("/.well-known/oauth-authorization-server", OAuthTestApp.Token)).AssertOk()
            .AssertJsonPath("scopes_supported.1", "orders:write");
    }

    [Fact]
    public async Task RepeatedKeyIsPublishedOnce()
    {
        var retired = SigningKeys.PublicKeyOf(SigningKeys.Generate());
        var app = await OAuthTestApp.StartAsync(environment: $"OAUTH_PREVIOUS_KEYS={OAuthTestApp.PublicKey},{retired},{retired}\n");
        await using var appLifetime = app.ConfigureAwait(true);
        var response = (await app.Http.GetAsync("/oauth/jwks", OAuthTestApp.Token)).AssertOk();
        using var document = JsonDocument.Parse(response.Body);
        Assert.Equal(2, document.RootElement.GetProperty("keys").GetArrayLength());
    }

    [Fact]
    public async Task RotatedKeyStaysPublishedAndItsTokensStayValid()
    {
        var retired = SigningKeys.Generate();
        var app = await OAuthTestApp.StartAsync(environment: $"OAUTH_PREVIOUS_KEYS={SigningKeys.PublicKeyOf(retired)}\n");
        await using var appLifetime = app.ConfigureAwait(true);
        var response = (await app.Http.GetAsync("/oauth/jwks", OAuthTestApp.Token)).AssertOk();
        using var document = JsonDocument.Parse(response.Body);
        var keys = document.RootElement.GetProperty("keys").EnumerateArray().ToArray();

        Assert.Equal(2, keys.Length);
        Assert.Equal(2, keys.Select(key => key.GetProperty("kid").GetString()).Distinct(StringComparer.Ordinal).Count());
        Assert.All(keys, key =>
        {
            Assert.Equal(["e", "kty", "n", "kid", "alg", "use"], key.EnumerateObject().Select(member => member.Name));
            Assert.Equal("RS256", key.GetProperty("alg").GetString());
        });

        var token = (await new OAuthBrowser(app).SignInAsync(await app.CreatePublicClientAsync())).JsonPath("access_token")!;
        using var header = JsonDocument.Parse(System.Buffers.Text.Base64Url.DecodeFromChars(token.Split('.')[0]));
        Assert.Equal("at+jwt", header.RootElement.GetProperty("typ").GetString());
        Assert.Equal(keys[0].GetProperty("kid").GetString(), header.RootElement.GetProperty("kid").GetString());
    }
}
