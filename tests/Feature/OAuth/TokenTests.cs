using Larasharp.Framework.OAuth;
using Larasharp.Tests.Support.OAuth;
using Xunit;

namespace Larasharp.Tests.Feature.OAuth;

public sealed class TokenTests
{
    [Fact]
    public async Task RefreshRotatesAndReuseRevokesTheFamily()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        var client = await app.CreatePublicClientAsync();
        var first = await new OAuthBrowser(app).SignInAsync(client);
        var second = (await app.RefreshAsync(client, first.JsonPath("refresh_token")!)).AssertOk();
        Assert.NotEqual(first.JsonPath("refresh_token"), second.JsonPath("refresh_token"));
        (await app.OrdersAsync(second.JsonPath("access_token"))).AssertOk();

        (await app.RefreshAsync(client, first.JsonPath("refresh_token")!)).AssertBadRequest().AssertJsonPath("error", "invalid_grant");

        (await app.RefreshAsync(client, second.JsonPath("refresh_token")!)).AssertBadRequest();
        (await app.OrdersAsync(second.JsonPath("access_token"))).AssertUnauthorized();
    }

    [Fact]
    public async Task RefreshCanNarrowButNeverWidenTheApprovedAccess()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        var client = await app.CreatePublicClientAsync();
        var other = await app.CreatePublicClientAsync();
        var token = (await new OAuthBrowser(app).SignInAsync(client, "orders:read")).JsonPath("refresh_token")!;

        (await app.RefreshAsync(client, token, ("scope", "orders:read orders:write"))).AssertBadRequest().AssertJsonPath("error", "invalid_scope");
        (await app.RefreshAsync(client, token, ("resource", OAuthTestApp.Files))).AssertBadRequest().AssertJsonPath("error", "invalid_target");
        (await app.RefreshAsync(other, token)).AssertBadRequest().AssertJsonPath("error", "invalid_grant");

        var wide = (await new OAuthBrowser(app).SignInAsync(client, "orders:read orders:write")).JsonPath("refresh_token")!;
        var narrow = (await app.RefreshAsync(client, wide, ("scope", "orders:read"))).AssertOk().AssertJsonPath("scope", "orders:read");
        (await app.RefreshAsync(client, narrow.JsonPath("refresh_token")!)).AssertOk().AssertJsonPath("scope", "orders:read orders:write");
        (await app.RefreshAsync(client, token)).AssertOk();
    }

    [Fact]
    public async Task ExpiredTokensAreRefused()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        var client = await app.CreatePublicClientAsync();
        var tokens = await new OAuthBrowser(app).SignInAsync(client);
        app.Time.Advance(TimeSpan.FromMinutes(16));
        (await app.OrdersAsync(tokens.JsonPath("access_token"))).AssertUnauthorized();
        app.Time.Advance(TimeSpan.FromDays(30));
        (await app.RefreshAsync(client, tokens.JsonPath("refresh_token")!)).AssertBadRequest();
    }

    [Fact]
    public async Task ClientCredentialsActForTheClientOnly()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        var created = await app.CreateClientAsync(new NewOAuthClient("Worker")
        {
            GrantTypes = [OAuthGrantTypes.ClientCredentials],
            Scopes = ["orders:read"],
        });
        var (id, secret) = (created.Client.Id, created.Secret!.Reveal());
        KeyValuePair<string, string>[] grant = [new("grant_type", "client_credentials"), new("scope", "orders:read")];

        var token = (await app.TokenAsync(grant, app.Http.WithBasicAuth(id, secret))).AssertOk().AssertJsonMissingPath("refresh_token");
        (await app.OrdersAsync(token.JsonPath("access_token"))).AssertOk().AssertJsonPath("client", id).AssertJsonPath("user", (string?)null);
        (await app.TokenAsync([.. grant, new("client_id", id), new("client_secret", secret)])).AssertOk();

        (await app.TokenAsync(grant, app.Http.WithBasicAuth(id, "wrong"))).AssertUnauthorized()
            .AssertHeader("WWW-Authenticate", "Basic realm=\"oauth\"")
            .AssertJsonPath("error", "invalid_client");
        (await app.TokenAsync([.. grant, new("client_id", id)])).AssertUnauthorized();
        (await app.TokenAsync([.. grant, new("client_id", "other")], app.Http.WithBasicAuth(id, secret))).AssertBadRequest();
        (await app.TokenAsync([.. grant, new("client_secret", secret)], app.Http.WithBasicAuth(id, secret))).AssertBadRequest();
        (await app.TokenAsync(grant, app.Http.WithHeader("Authorization", "Basic !!!"))).AssertUnauthorized();
        (await app.TokenAsync(grant)).AssertUnauthorized();
        KeyValuePair<string, string>[] wide = [new("grant_type", "client_credentials"), new("scope", "orders:write")];
        (await app.TokenAsync(wide, app.Http.WithBasicAuth(id, secret))).AssertBadRequest().AssertJsonPath("error", "invalid_scope");
        (await app.TokenAsync([.. grant, new("resource", "https://other.example.com")], app.Http.WithBasicAuth(id, secret)))
            .AssertBadRequest().AssertJsonPath("error", "invalid_target");
    }

    [Fact]
    public async Task ClientsThatCannotWorkAreNotCreated()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        var valid = new NewOAuthClient("Client") { RedirectUris = [OAuthBrowser.Callback] };
        NewOAuthClient[] drafts =
        [
            valid with { Name = " " },
            valid with { GrantTypes = [] },
            valid with { GrantTypes = ["password"] },
            valid with { RedirectUris = [] },
            valid with { Scopes = ["missing"] },
            valid with { GrantTypes = [OAuthGrantTypes.ClientCredentials] },
            valid with { GrantTypes = [OAuthGrantTypes.ClientCredentials], Scopes = ["orders:read"], IsConfidential = false },
        ];
        foreach (var draft in drafts)
            await Assert.ThrowsAnyAsync<ArgumentException>(() => app.CreateClientAsync(draft));
    }

    [Theory]
    [InlineData("no-separator")]
    [InlineData(":secret")]
    [InlineData("client:")]
    public async Task IncompleteBasicCredentialsAreRefused(string credentials)
    {
        var app = await OAuthTestApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        var header = "Basic " + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(credentials));
        (await app.TokenAsync([new("grant_type", "client_credentials")], app.Http.WithHeader("Authorization", header))).AssertUnauthorized();
    }

    [Fact]
    public async Task ConfidentialClientMustAuthenticateToRedeemACode()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        var created = await app.CreateClientAsync(new NewOAuthClient("Server") { RedirectUris = [OAuthBrowser.Callback] });
        var id = created.Client.Id;
        var browser = new OAuthBrowser(app);
        var code = await browser.GetCodeAsync(browser.Request(id));

        (await browser.RedeemAsync(id, code)).AssertUnauthorized();
        var form = browser.CodeForm(id, code);
        (await app.TokenAsync(form, app.Http.WithBasicAuth(id, created.Secret!.Reveal()))).AssertOk();
    }

    [Fact]
    public async Task MalformedTokenRequestsAreRefused()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        var client = await app.CreatePublicClientAsync();
        (await app.Http.PostJsonAsync("/oauth/token", new Dictionary<string, string>(StringComparer.Ordinal), OAuthTestApp.Token))
            .AssertBadRequest().AssertJsonPath("error", "invalid_request").AssertHeader("Cache-Control", "no-store");
        (await app.TokenAsync([new("client_id", client), new("client_id", client)])).AssertBadRequest();
        (await app.TokenAsync([new("client_id", client)])).AssertBadRequest();
        (await app.TokenAsync([new("client_id", client), new("grant_type", new string('g', 9000))])).AssertBadRequest();
        (await app.TokenAsync([new("client_id", client), new("client_secret", "surprise")])).AssertUnauthorized();
    }

    [Fact]
    public async Task IntrospectionServesTrustedClientsOnly()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        var client = await app.CreatePublicClientAsync();
        var api = await app.CreateClientAsync(new NewOAuthClient("API") { RedirectUris = [OAuthBrowser.Callback] });
        var secret = api.Secret!.Reveal();
        var tokens = await new OAuthBrowser(app).SignInAsync(client);
        var access = tokens.JsonPath("access_token")!;

        (await app.IntrospectAsync(api.Client.Id, secret, access)).AssertOk()
            .AssertJsonPath("active", true)
            .AssertJsonPath("iss", OAuthTestApp.Issuer)
            .AssertJsonPath("aud", OAuthTestApp.Api)
            .AssertJsonPath("sub", "alice")
            .AssertJsonPath("client_id", client)
            .AssertJsonPath("scope", "orders:read")
            .AssertJsonPath("token_type", "Bearer");
        (await app.IntrospectAsync(api.Client.Id, secret, tokens.JsonPath("refresh_token")!)).AssertJsonPath("active", false);
        (await app.IntrospectAsync(api.Client.Id, secret, "unknown")).AssertOk().AssertExactJson(new { active = false });
        (await app.FormAsync("/oauth/introspect", [new("token", access), new("client_id", client)])).AssertUnauthorized();
        (await app.IntrospectAsync(api.Client.Id, "wrong", access)).AssertUnauthorized();

        var browser = new OAuthBrowser(app);
        var form = browser.CodeForm(api.Client.Id, await browser.GetCodeAsync(browser.Request(api.Client.Id)));
        var own = (await app.TokenAsync(form, app.Http.WithBasicAuth(api.Client.Id, secret))).AssertOk().JsonPath("refresh_token")!;
        (await app.IntrospectAsync(api.Client.Id, secret, own)).AssertJsonPath("active", true).AssertJsonPath("sub", "alice");
    }

    [Theory]
    [InlineData("access_token")]
    [InlineData("refresh_token")]
    public async Task RevokingEitherTokenEndsTheGrant(string kind)
    {
        var app = await OAuthTestApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        var client = await app.CreatePublicClientAsync();
        var other = await app.CreatePublicClientAsync();
        var tokens = await new OAuthBrowser(app).SignInAsync(client);
        var token = tokens.JsonPath(kind)!;

        (await app.FormAsync("/oauth/revoke", [new("client_id", other), new("token", token)])).AssertBadRequest();
        (await app.OrdersAsync(tokens.JsonPath("access_token"))).AssertOk();
        (await app.FormAsync("/oauth/revoke", [new("client_id", client), new("token", "unknown")])).AssertOk();
        (await app.FormAsync("/oauth/revoke", [new("client_id", client)])).AssertBadRequest();
        for (var attempt = 0; attempt < 2; attempt++)
            (await app.FormAsync("/oauth/revoke", [new("client_id", client), new("token", token)])).AssertOk();

        (await app.OrdersAsync(tokens.JsonPath("access_token"))).AssertUnauthorized();
        (await app.RefreshAsync(client, tokens.JsonPath("refresh_token")!)).AssertBadRequest();
    }
}
