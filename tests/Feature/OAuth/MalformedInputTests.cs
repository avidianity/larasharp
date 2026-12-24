using Larasharp.Framework.OAuth;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.OAuth;
using Xunit;

namespace Larasharp.Tests.Feature.OAuth;

/// <summary>Sends text that a database or a JSON writer cannot store. Nobody needs an account to send it.</summary>
public sealed class MalformedInputTests
{
    private const string ClientUrl = "https://client.example.com/oauth/client.json";

    [Theory]
    [InlineData("client_id")]
    [InlineData("redirect_uri")]
    public async Task NullCharacterInAClientParameterStaysOnTheServer(string name)
    {
        (await AuthorizeWithAsync(name, "x\0y")).AssertBadRequest().AssertHeaderMissing("Location").AssertJsonPath("error", "invalid_request");
    }

    [Theory]
    [InlineData("state")]
    [InlineData("scope")]
    [InlineData("resource")]
    public async Task NullCharacterInAnotherParameterReturnsToTheClient(string name)
    {
        var target = (await AuthorizeWithAsync(name, "a\0b")).AssertStatus(302).Header("Location")!;
        Assert.StartsWith(OAuthBrowser.Callback, target, StringComparison.Ordinal);
        Assert.Equal("invalid_request", OAuthBrowser.Query(target)["error"]);
        Assert.DoesNotContain("%00", target, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("client_name")]
    [InlineData("client_id")]
    public async Task MetadataDocumentWithBrokenTextIsRefused(string field)
    {
        var app = await OAuthTestApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        app.Metadata.Documents[ClientUrl] =
            $$"""{"client_id":"{{ClientUrl}}","client_name":"A","redirect_uris":["{{OAuthBrowser.Callback}}"],"{{field}}":"\ud800"}""";
        var browser = new OAuthBrowser(app);
        (await browser.AuthorizeAsync(browser.Request(ClientUrl))).AssertBadRequest().AssertJsonPath("error", "invalid_client");
    }

    [Fact]
    public async Task ImpossibleLoopbackPortIsRefusedBeforeTheConsentPage()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        var created = await app.CreateClientAsync(new NewOAuthClient("CLI") { IsConfidential = false, RedirectUris = ["http://127.0.0.1/cb"] });
        var browser = new OAuthBrowser(app);
        var request = browser.Request(created.Client.Id);
        request["redirect_uri"] = "http://127.0.0.1:99999/cb";
        (await browser.AuthorizeAsync(request)).AssertBadRequest().AssertJsonPath("error", "invalid_request");
        request["redirect_uri"] = "http://127.0.0.1:65535/cb";
        (await browser.OpenAsync(await browser.BeginAsync(request))).AssertOk().AssertJsonPath("client.is_loopback", true);
    }

    [Fact]
    public async Task BrokenCredentialsAndDecisionsAreRefused()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        (await app.IntrospectAsync("x%00y", "secret", "any")).AssertUnauthorized().AssertJsonPath("error", "invalid_client");
        (await app.TokenAsync([new("client_id", "x\0y")])).AssertBadRequest().AssertJsonPath("error", "invalid_request");

        var browser = new OAuthBrowser(app);
        var id = await browser.BeginAsync(browser.Request(await app.CreatePublicClientAsync()));
        (await browser.OpenAsync("%00")).AssertStatus(400);
        await browser.OpenAsync(id);
        (await browser.SendRawDecisionAsync(id, """{"approval_token":"\ud800"}""")).AssertForbidden()
            .AssertJsonPath("error", "invalid_approval_token");
    }

    private static async Task<TestResponse> AuthorizeWithAsync(string name, string value)
    {
        var app = await OAuthTestApp.StartAsync().ConfigureAwait(false);
        await using var appLifetime = app.ConfigureAwait(false);
        var browser = new OAuthBrowser(app);
        var request = browser.Request(await app.CreatePublicClientAsync().ConfigureAwait(false));
        request[name] = value;
        return await browser.AuthorizeAsync(request).ConfigureAwait(false);
    }
}
