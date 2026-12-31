using Larasharp.Framework.Authentication;
using Larasharp.Framework.OAuth.Contracts;
using Larasharp.Framework.OAuth.Tokens;
using Larasharp.Tests.Support.Bootstrap;
using Larasharp.Tests.Support.OAuth;
using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Feature.OAuth;

public sealed class ResourceProtectionTests
{
    private const string Metadata = "resource_metadata=\"https://auth.example.com/.well-known/oauth-protected-resource/api\"";

    [Fact]
    public async Task MissingInvalidAndNarrowTokensGetTheRightChallenge()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        var client = await app.CreatePublicClientAsync();
        var token = (await new OAuthBrowser(app).SignInAsync(client)).JsonPath("access_token")!;

        (await app.OrdersAsync(null)).AssertUnauthorized()
            .AssertHeader("WWW-Authenticate", $"Bearer scope=\"orders:read\", {Metadata}");
        (await app.OrdersAsync("garbage")).AssertUnauthorized()
            .AssertHeader("WWW-Authenticate", $"Bearer error=\"invalid_token\", scope=\"orders:read\", {Metadata}");
        var narrow = (await app.Http.WithBearerToken(token).PostJsonAsync("/api/orders", new object(), OAuthTestApp.Token)).AssertForbidden();
        Assert.Equal(
            $"Bearer error=\"insufficient_scope\", scope=\"orders:read orders:write\", {Metadata}, "
            + "error_description=\"The access token does not have the required scope.\"",
            narrow.Header("WWW-Authenticate"));

        var wide = (await new OAuthBrowser(app).SignInAsync(client, "orders:read orders:write")).JsonPath("access_token")!;
        (await app.Http.WithBearerToken(wide).PostJsonAsync("/api/orders", new object(), OAuthTestApp.Token)).AssertNoContent();
        (await app.OrdersAsync(wide)).AssertOk().AssertJsonPath("can_write", true);
    }

    [Fact]
    public async Task TokenWorksOnlyForTheResourceItWasIssuedFor()
    {
        var app = await OAuthTestApp.StartAsync(options => options.ExternalResource("https://mcp.example.com/mcp"));
        await using var appLifetime = app.ConfigureAwait(true);
        var client = await app.CreatePublicClientAsync();
        var browser = new OAuthBrowser(app);

        foreach (var (resource, orders, files) in new[]
        {
            (OAuthTestApp.Api, 200, 401),
            (OAuthTestApp.Files, 401, 204),
            ("https://mcp.example.com/mcp", 401, 401),
        })
        {
            var request = browser.Request(client);
            request["resource"] = resource;
            var form = browser.CodeForm(client, await browser.GetCodeAsync(request));
            form["resource"] = resource;
            var token = (await app.TokenAsync(form)).AssertOk().JsonPath("access_token");
            Assert.Equal(orders, (await app.OrdersAsync(token)).Status);
            Assert.Equal(files, (await app.OrdersAsync(token, "/files/list")).Status);
        }
    }

    [Theory]
    [InlineData("/files")]
    [InlineData("/files/")]
    [InlineData("/files/x")]
    [InlineData("/FILES")]
    public async Task ForwardedPrefixNeverChoosesTheResource(string prefix)
    {
        var app = await OAuthTestApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        var (id, secret) = await app.CreateServiceClientAsync();
        var token = (await app.TokenAsync(
            [
                new("grant_type", "client_credentials"), new("client_id", id), new("client_secret", secret),
                new("scope", "orders:read"), new("resource", OAuthTestApp.Files),
            ]))
            .AssertOk().JsonPath("access_token")!;
        (await app.OrdersAsync(token, "/files/list")).AssertNoContent();

        var http = app.Http.WithBearerToken(token).WithHeader("X-Forwarded-Prefix", prefix);
        foreach (var path in new[] { "/api/orders", "/api/profile", "/files/list" })
        {
            var refused = (await http.GetAsync(path, OAuthTestApp.Token)).AssertUnauthorized();
            Assert.DoesNotContain("resource_metadata", refused.Header("WWW-Authenticate"), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task OAuthAndSessionTokensNeverReplaceEachOther()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        var client = await app.CreatePublicClientAsync();
        var oauth = (await new OAuthBrowser(app).SignInAsync(client)).JsonPath("access_token")!;
        var jwt = await JourneyState.IssueJwtAsync(app.Web, "alice", OAuthTestApp.Token);

        (await app.OrdersAsync(jwt.AccessToken, "/internal/account")).AssertNoContent();
        (await app.OrdersAsync(oauth, "/internal/account")).AssertUnauthorized();
        (await app.OrdersAsync(jwt.AccessToken)).AssertUnauthorized();
        var signedIn = await app.Http.ActingAs("alice").GetAsync("/api/orders", OAuthTestApp.Token);
        signedIn.AssertUnauthorized();
        (await app.Http.WithBearerToken(oauth).GetAsync("/oauth/requests/any", OAuthTestApp.Token)).AssertUnauthorized();
    }

    [Theory]
    [InlineData("JWT", OAuthTestApp.Issuer)]
    [InlineData("at+jwt", "https://other.example.com")]
    public async Task ForgedHeaderTypeOrIssuerIsRefusedEvenWithTheRightKey(string type, string issuer)
    {
        var app = await OAuthTestApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        var client = await app.CreatePublicClientAsync();
        var real = (await new OAuthBrowser(app).SignInAsync(client)).JsonPath("access_token")!;
        var keys = app.Web.Services.GetRequiredService<SigningKeys>();
        var tokens = new JwtTokenService(
            new JwtOptions { Algorithm = keys.Algorithm, SigningKey = keys.Active, Issuer = issuer, HeaderType = type }, app.Time);
        using var payload = JsonDocument.Parse(System.Buffers.Text.Base64Url.DecodeFromChars(real.Split('.')[1]));
        var claims = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var name in new[] { "sub", "aud", "client_id", "scope", "grant_id" })
            claims[name] = payload.RootElement.GetProperty(name).GetString();

        (await app.OrdersAsync(tokens.CreateToken(claims, tokenType: null))).AssertUnauthorized();
        (await app.OrdersAsync(real)).AssertOk();
    }

    [Fact]
    public async Task AuthAttributeSendsTheSameDiscoveryChallenge()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        (await app.OrdersAsync(null, "/api/profile")).AssertUnauthorized().AssertHeader("WWW-Authenticate", $"Bearer {Metadata}");
        (await app.OrdersAsync("garbage", "/api/profile")).AssertUnauthorized()
            .AssertHeader("WWW-Authenticate", $"Bearer error=\"invalid_token\", {Metadata}");
        (await app.OrdersAsync(null, "/api/shared")).AssertUnauthorized().AssertHeader("WWW-Authenticate", $"Bearer {Metadata}");
        (await app.OrdersAsync(null, "/files/profile")).AssertUnauthorized().AssertHeader("WWW-Authenticate", "Bearer");
        (await app.OrdersAsync(null, "/internal/account")).AssertUnauthorized().AssertHeader("WWW-Authenticate", "Bearer");
        var token = (await new OAuthBrowser(app).SignInAsync(await app.CreatePublicClientAsync())).JsonPath("access_token");
        (await app.OrdersAsync(token, "/api/profile")).AssertNoContent();
    }

    [Fact]
    public async Task ResourceWithEncodedCharactersAcceptsItsTokens()
    {
        const string Resource = "https://auth.example.com/café";
        var app = await OAuthTestApp.StartAsync(options => options.Resource(Resource));
        await using var appLifetime = app.ConfigureAwait(true);
        var (id, secret) = await app.CreateServiceClientAsync();
        var token = (await app.TokenAsync(
            [
                new("grant_type", "client_credentials"), new("client_id", id), new("client_secret", secret),
                new("scope", "orders:read"), new("resource", Resource),
            ]))
            .AssertOk().JsonPath("access_token");
        (await app.OrdersAsync(token, "/caf%C3%A9/orders")).AssertOk().AssertJsonPath("client", id);
        (await app.OrdersAsync(token)).AssertUnauthorized();
    }

    [Fact]
    public async Task RevokedClientLosesAccessAtOnce()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        var client = await app.CreatePublicClientAsync();
        var tokens = await new OAuthBrowser(app).SignInAsync(client);
        await app.UseAsync<IOAuthClients, bool>(clients => clients.RevokeAsync(client, OAuthTestApp.Token));
        (await app.OrdersAsync(tokens.JsonPath("access_token"))).AssertUnauthorized();
        (await app.RefreshAsync(client, tokens.JsonPath("refresh_token")!)).AssertUnauthorized().AssertJsonPath("error", "invalid_client");
    }

    [Fact]
    public async Task UserWhoseIdMatchesClientIdStillAuthenticatesAsThatUser()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var lifetime = app.ConfigureAwait(true);
        var browser = new OAuthBrowser(app);
        var clientId = await app.CreatePublicClientAsync();
        var token = (await browser.RedeemAsync(clientId, await browser.GetCodeAsync(browser.Request(clientId), user: clientId)))
            .AssertOk().JsonPath("access_token");

        (await app.OrdersAsync(token)).AssertOk()
            .AssertJsonPath("user", clientId)
            .AssertJsonPath("client", clientId);
    }
}
