using Larasharp.Framework.OAuth;
using Larasharp.Framework.OAuth.Contracts;
using Larasharp.Tests.Support.OAuth;
using Xunit;

namespace Larasharp.Tests.Feature.OAuth;

public sealed class ConsentTests
{
    [Fact]
    public async Task AnotherBrowserOrUserCannotReadOrDecideARequest()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var lifetime = app.ConfigureAwait(true);
        var client = await app.CreatePublicClientAsync();
        var browser = new OAuthBrowser(app);
        var attacker = new OAuthBrowser(app);
        var id = await browser.BeginAsync(browser.Request(client));
        var attackerId = await attacker.BeginAsync(attacker.Request(client));

        (await new OAuthBrowser(app).OpenAsync(id)).AssertNotFound().AssertJsonPath("error", "request_not_found");
        (await attacker.OpenAsync(id)).AssertNotFound();
        (await browser.OpenAsync(attackerId)).AssertNotFound();

        var token = (await browser.OpenAsync(id)).AssertOk().JsonPath("approval_token");
        (await browser.OpenAsync(id, "mallory")).AssertNotFound();
        (await browser.SendDecisionAsync(id, token, user: "mallory")).AssertForbidden().AssertJsonPath("error", "invalid_approval_token");
        (await attacker.SendDecisionAsync(id, token)).AssertForbidden();
        (await browser.SendDecisionAsync(id, token)).AssertOk();
        (await browser.SendDecisionAsync(id, token)).AssertNotFound();
    }

    [Fact]
    public async Task DecisionNeedsItsTokenATrustedOriginAndJson()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var lifetime = app.ConfigureAwait(true);
        var browser = new OAuthBrowser(app);
        var id = await browser.BeginAsync(browser.Request(await app.CreatePublicClientAsync()));
        var token = (await browser.OpenAsync(id)).AssertOk().JsonPath("approval_token");

        (await browser.SendDecisionAsync(id, null)).AssertForbidden();
        (await browser.SendDecisionAsync(id, "guess")).AssertForbidden();
        (await browser.SendDecisionAsync(id, token, origin: "https://evil.example.com")).AssertForbidden()
            .AssertJsonPath("error", "invalid_origin");
        (await browser.SendDecisionAsync(id, token, origin: "null")).AssertForbidden();
        (await app.FormAsync($"/oauth/requests/{id}/approve", [new("approval_token", token!)], app.Http.ActingAs("alice"))).AssertNotFound();
        (await app.Http.GetAsync($"/oauth/requests/{id}", OAuthTestApp.Token)).AssertUnauthorized()
            .AssertJsonPath("error", "login_required");
        (await browser.SendDecisionAsync(id, token, origin: "https://app.example.com")).AssertOk();
    }

    [Fact]
    public async Task AccessTokenCannotApproveMoreAccessForItsUser()
    {
        var app = await OAuthTestApp.StartAsync(options => options.UserGuard = "oauth");
        await using var lifetime = app.ConfigureAwait(true);
        var browser = new OAuthBrowser(app);
        var client = await app.CreatePublicClientAsync();
        var id = await browser.BeginAsync(browser.Request(client));

        (await browser.OpenAsync(id)).AssertUnauthorized();
    }

    [Fact]
    public async Task DenialReturnsAccessDeniedAndExpiredRequestsDisappear()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var lifetime = app.ConfigureAwait(true);
        var browser = new OAuthBrowser(app);
        var request = browser.Request(await app.CreatePublicClientAsync());

        var denied = await browser.DecideAsync(await browser.BeginAsync(request), "deny");
        var answer = OAuthBrowser.Query(denied.AssertOk().JsonPath("redirect_to")!);
        Assert.Equal("access_denied", answer["error"]);
        Assert.Equal("state-1", answer["state"]);
        Assert.Equal(OAuthTestApp.Issuer, answer["iss"]);
        Assert.False(answer.ContainsKey("code"));

        var id = await browser.BeginAsync(request);
        app.Time.Advance(TimeSpan.FromMinutes(11));
        (await browser.OpenAsync(id)).AssertNotFound();
    }

    [Fact]
    public async Task ConsentIsRememberedPerScopeAndUserUntilRevoked()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var lifetime = app.ConfigureAwait(true);
        var client = await app.CreatePublicClientAsync();
        var browser = new OAuthBrowser(app);
        var tokens = await browser.SignInAsync(client);

        Assert.False(await AsksAsync(browser, browser.Request(client)));
        Assert.True(await AsksAsync(browser, browser.Request(client), "bob"));
        Assert.True(await AsksAsync(browser, browser.Request(client, "orders:read orders:write")));
        var files = browser.Request(client);
        files["resource"] = OAuthTestApp.Files;
        Assert.True(await AsksAsync(browser, files));

        var consent = Assert.Single(await app.UseAsync<IOAuthConsents, IReadOnlyList<OAuthConsent>>(consents =>
            consents.ListAsync("alice", OAuthTestApp.Token)));
        Assert.Equal((client, OAuthTestApp.Api), (consent.ClientId, consent.Resource));
        Assert.Equal(["orders:read"], consent.Scopes);

        await RevokeAsync(app, consents => consents.RevokeAsync("alice", client, OAuthTestApp.Token));
        Assert.True(await AsksAsync(browser, browser.Request(client)));
        (await app.OrdersAsync(tokens.JsonPath("access_token"))).AssertUnauthorized();

        var again = await browser.SignInAsync(client);
        await RevokeAsync(app, consents => consents.RevokeAllAsync("alice", OAuthTestApp.Token));
        Assert.True(await AsksAsync(browser, browser.Request(client)));
        (await app.OrdersAsync(again.JsonPath("access_token"))).AssertUnauthorized();
    }

    [Fact]
    public async Task FirstPartyClientSkipsConsentAndRevokedClientLosesItsRequests()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var lifetime = app.ConfigureAwait(true);
        var client = (await app.CreateClientAsync(new NewOAuthClient("Portal")
        {
            IsConfidential = false,
            IsFirstParty = true,
            RedirectUris = [OAuthBrowser.Callback],
        })).Client.Id;
        var browser = new OAuthBrowser(app);
        Assert.False(await AsksAsync(browser, browser.Request(client)));

        var id = await browser.BeginAsync(browser.Request(client));
        var token = (await browser.OpenAsync(id)).JsonPath("approval_token");
        Assert.True(await app.UseAsync<IOAuthClients, bool>(clients => clients.RevokeAsync(client, OAuthTestApp.Token)));
        (await browser.OpenAsync(id)).AssertNotFound();
        (await browser.SendDecisionAsync(id, token)).AssertNotFound();
        (await browser.AuthorizeAsync(browser.Request(client))).AssertBadRequest();
        Assert.False(await app.UseAsync<IOAuthClients, bool>(clients => clients.RevokeAsync("missing", OAuthTestApp.Token)));
    }

    private static async Task<bool> AsksAsync(OAuthBrowser browser, IEnumerable<KeyValuePair<string, string?>> request, string user = "alice")
    {
        var opened = await browser.OpenAsync(await browser.BeginAsync(request).ConfigureAwait(false), user).ConfigureAwait(false);
        return opened.AssertOk().JsonPath<bool>("consent_required");
    }

    private static Task<bool> RevokeAsync(OAuthTestApp app, Func<IOAuthConsents, Task> revoke) =>
        app.UseAsync<IOAuthConsents, bool>(async consents =>
        {
            await revoke(consents).ConfigureAwait(false);
            return true;
        });
}
