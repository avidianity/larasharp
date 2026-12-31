using Larasharp.Framework.OAuth;
using Larasharp.Tests.Support.OAuth;
using Xunit;

namespace Larasharp.Tests.Feature.OAuth;

public sealed class AuthorizationCodeTests
{
    [Fact]
    public async Task ClientSignsAUserInAndReadsAProtectedResource()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var lifetime = app.ConfigureAwait(true);
        var client = await app.CreatePublicClientAsync();
        var browser = new OAuthBrowser(app);

        var id = await browser.BeginAsync(browser.Request(client));
        (await browser.OpenAsync(id)).AssertOk()
            .AssertHeader("Cache-Control", "no-store")
            .AssertJsonPath("client.name", "Reports")
            .AssertJsonPath("client.redirect_host", "client.example.com")
            .AssertJsonPath("client.is_loopback", false)
            .AssertJsonPath("scopes.0.name", "orders:read")
            .AssertJsonPath("scopes.0.description", "Read your orders")
            .AssertJsonPath("resource", OAuthTestApp.Api)
            .AssertJsonPath("consent_required", true);
        var decided = await browser.DecideAsync(id);
        var answer = OAuthBrowser.Query(decided.AssertOk().JsonPath("redirect_to")!);
        Assert.Equal("state-1", answer["state"]);
        Assert.Equal(OAuthTestApp.Issuer, answer["iss"]);

        var tokens = (await browser.RedeemAsync(client, answer["code"])).AssertOk()
            .AssertHeader("Cache-Control", "no-store")
            .AssertJsonPath("token_type", "Bearer")
            .AssertJsonPath("expires_in", 900)
            .AssertJsonPath("scope", "orders:read");
        (await app.OrdersAsync(tokens.JsonPath("access_token"))).AssertOk()
            .AssertJsonPath("user", "alice")
            .AssertJsonPath("client", client)
            .AssertJsonPath("can_write", false);
    }

    [Theory]
    [InlineData("code_challenge_method", "plain", "invalid_request")]
    [InlineData("code_challenge_method", null, "invalid_request")]
    [InlineData("code_challenge", null, "invalid_request")]
    [InlineData("code_challenge", "short", "invalid_request")]
    [InlineData("response_type", "token", "unsupported_response_type")]
    [InlineData("response_mode", "fragment", "invalid_request")]
    [InlineData("scope", "orders:read admin", "invalid_scope")]
    [InlineData("resource", "https://other.example.com/api", "invalid_target")]
    [InlineData("resource", "not a uri", "invalid_target")]
    public async Task RequestErrorsGoBackToAKnownClient(string name, string? value, string error)
    {
        var app = await OAuthTestApp.StartAsync();
        await using var lifetime = app.ConfigureAwait(true);
        var browser = new OAuthBrowser(app);
        var request = browser.Request(await app.CreatePublicClientAsync());
        request[name] = value;

        var response = await browser.AuthorizeAsync(request);

        response.AssertStatus(302);
        var target = response.Header("Location")!;
        Assert.StartsWith(OAuthBrowser.Callback + "?", target, StringComparison.Ordinal);
        var answer = OAuthBrowser.Query(target);
        Assert.Equal(error, answer["error"]);
        Assert.Equal("state-1", answer["state"]);
        Assert.Equal(OAuthTestApp.Issuer, answer["iss"]);
    }

    [Theory]
    [InlineData("https://client.example.com/callback/")]
    [InlineData("https://client.example.com/callback?next=evil")]
    [InlineData("https://client.example.com/callback/../evil")]
    [InlineData("https://client.example.com:8443/callback")]
    [InlineData("https://client.example.com.evil.com/callback")]
    [InlineData("https://client.example.com@evil.com/callback")]
    [InlineData("https://CLIENT.example.com/callback")]
    [InlineData("http://client.example.com/callback")]
    [InlineData("https://client.example.com/callback#fragment")]
    public async Task UnregisteredRedirectUriNeverReceivesTheBrowser(string address)
    {
        var app = await OAuthTestApp.StartAsync();
        await using var lifetime = app.ConfigureAwait(true);
        var browser = new OAuthBrowser(app);
        var request = browser.Request(await app.CreatePublicClientAsync());
        request["redirect_uri"] = address;

        (await browser.AuthorizeAsync(request)).AssertBadRequest()
            .AssertHeaderMissing("Location")
            .AssertHeader("X-Frame-Options", "DENY")
            .AssertJsonPath("error", "invalid_request");
    }

    [Fact]
    public async Task RepeatedParametersAndUnknownClientsAreRefused()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var lifetime = app.ConfigureAwait(true);
        var browser = new OAuthBrowser(app);
        var client = await app.CreatePublicClientAsync();
        var request = browser.Request(client).ToList();

        (await browser.AuthorizeAsync([.. request, new("redirect_uri", "https://evil.example.com")])).AssertBadRequest();
        (await browser.AuthorizeAsync([.. request, new("client_id", "other")])).AssertBadRequest();
        (await browser.AuthorizeAsync(browser.Request("unknown"))).AssertBadRequest().AssertJsonPath("error", "invalid_client");
        var twoStates = await browser.AuthorizeAsync([.. request, new("state", "again")]);
        Assert.False(OAuthBrowser.Query(twoStates.Header("Location")!).ContainsKey("state"));
        var twoResources = await browser.AuthorizeAsync([.. request, new("resource", OAuthTestApp.Files)]);
        Assert.Equal("invalid_target", OAuthBrowser.Query(twoResources.Header("Location")!)["error"]);
        var longState = browser.Request(client);
        longState["state"] = new string('s', 3000);
        Assert.Equal("invalid_request", OAuthBrowser.Query((await browser.AuthorizeAsync(longState)).Header("Location")!)["error"]);
    }

    [Fact]
    public async Task LoopbackRedirectAcceptsAnyPortAndAlwaysAsksForConsent()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var lifetime = app.ConfigureAwait(true);
        var client = (await app.CreateClientAsync(new NewOAuthClient("CLI")
        {
            IsConfidential = false,
            IsFirstParty = true,
            RedirectUris = ["http://127.0.0.1/callback"],
        })).Client.Id;
        var browser = new OAuthBrowser(app);
        var request = browser.Request(client);
        request["redirect_uri"] = "http://127.0.0.1:51004/callback";

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var id = await browser.BeginAsync(request);
            (await browser.OpenAsync(id)).AssertJsonPath("consent_required", true).AssertJsonPath("client.is_loopback", true);
            var target = (await browser.DecideAsync(id)).JsonPath("redirect_to")!;
            Assert.StartsWith("http://127.0.0.1:51004/callback?code=", target, StringComparison.Ordinal);
        }

        request["redirect_uri"] = "http://localhost:51004/callback";
        (await browser.AuthorizeAsync(request)).AssertBadRequest();
        request["redirect_uri"] = null;
        Assert.NotEmpty(await browser.BeginAsync(request));
    }

    [Fact]
    public async Task SecondUseOfACodeRevokesTheTokensOfTheFirst()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var lifetime = app.ConfigureAwait(true);
        var client = await app.CreatePublicClientAsync();
        var browser = new OAuthBrowser(app);
        var code = await browser.GetCodeAsync(browser.Request(client));
        var tokens = (await browser.RedeemAsync(client, code)).AssertOk();
        (await app.OrdersAsync(tokens.JsonPath("access_token"))).AssertOk();

        (await browser.RedeemAsync(client, code)).AssertBadRequest().AssertJsonPath("error", "invalid_grant");

        (await app.OrdersAsync(tokens.JsonPath("access_token"))).AssertUnauthorized();
        (await app.RefreshAsync(client, tokens.JsonPath("refresh_token")!)).AssertBadRequest();
    }

    [Theory]
    [InlineData("code_verifier", "wrong-verifier-wrong-verifier-wrong-verifier-1", "invalid_grant")]
    [InlineData("redirect_uri", "https://client.example.com/other", "invalid_grant")]
    [InlineData("resource", OAuthTestApp.Files, "invalid_target")]
    [InlineData("scope", "orders:read orders:write", "invalid_scope")]
    [InlineData("code_verifier", "short", "invalid_request")]
    [InlineData("code_verifier", "", "invalid_request")]
    [InlineData("grant_type", "password", "unsupported_grant_type")]
    [InlineData("grant_type", "client_credentials", "unauthorized_client")]
    public async Task CodeExchangeChecksEveryBinding(string name, string value, string error)
    {
        var app = await OAuthTestApp.StartAsync();
        await using var lifetime = app.ConfigureAwait(true);
        var client = await app.CreatePublicClientAsync();
        var browser = new OAuthBrowser(app);
        var form = browser.CodeForm(client, await browser.GetCodeAsync(browser.Request(client)));
        var valid = new Dictionary<string, string>(form, StringComparer.Ordinal);
        form[name] = value;

        (await app.TokenAsync(form)).AssertBadRequest().AssertJsonPath("error", error);

        var retry = await app.TokenAsync(valid);
        Assert.Equal(error == "invalid_grant" ? 400 : 200, retry.Status);
    }

    [Fact]
    public async Task ExpiredCodeAndCodeOfAnotherClientAreRefused()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var lifetime = app.ConfigureAwait(true);
        var client = await app.CreatePublicClientAsync();
        var other = await app.CreatePublicClientAsync();
        var browser = new OAuthBrowser(app);

        var stolen = await browser.GetCodeAsync(browser.Request(client));
        (await browser.RedeemAsync(other, stolen)).AssertBadRequest().AssertJsonPath("error", "invalid_grant");
        (await browser.RedeemAsync(client, stolen)).AssertOk();

        var late = await browser.GetCodeAsync(browser.Request(client));
        app.Time.Advance(TimeSpan.FromSeconds(61));
        (await browser.RedeemAsync(client, late)).AssertBadRequest().AssertJsonPath("error", "invalid_grant");
    }

    [Fact]
    public async Task RedirectUriMustBeIncludedAtTokenWhenSuppliedAtAuthorize()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var lifetime = app.ConfigureAwait(true);
        var client = await app.CreatePublicClientAsync();
        var browser = new OAuthBrowser(app);

        var code = await browser.GetCodeAsync(browser.Request(client));
        var omittedForm = browser.CodeForm(client, code);
        omittedForm.Remove("redirect_uri");
        (await app.TokenAsync(omittedForm)).AssertBadRequest().AssertJsonPath("error", "invalid_grant");
        (await browser.RedeemAsync(client, code)).AssertBadRequest().AssertJsonPath("error", "invalid_grant");

        var omittedAuthRequest = browser.Request(client);
        omittedAuthRequest["redirect_uri"] = null;
        var omittedCode = await browser.GetCodeAsync(omittedAuthRequest);
        var omittedTokenForm = browser.CodeForm(client, omittedCode);
        omittedTokenForm.Remove("redirect_uri");
        (await app.TokenAsync(omittedTokenForm)).AssertOk();

        var wrongRedirectCode = await browser.GetCodeAsync(omittedAuthRequest);
        var wrongRedirectForm = browser.CodeForm(client, wrongRedirectCode);
        wrongRedirectForm["redirect_uri"] = "https://client.example.com/other";
        (await app.TokenAsync(wrongRedirectForm)).AssertBadRequest().AssertJsonPath("error", "invalid_grant");
    }
}
