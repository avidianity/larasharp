using Larasharp.Framework.OAuth.Contracts;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.OAuth;
using Xunit;

namespace Larasharp.Tests.Feature.OAuth;

public sealed class SelfRegisteredClientTests
{
    private const string ClientUrl = "https://client.example.com/oauth/client.json";

    [Fact]
    public async Task MetadataDocumentIdentifiesAClient()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        Serve(app, """, "grant_types": ["authorization_code", "refresh_token"]""");
        var browser = new OAuthBrowser(app);
        var id = await browser.BeginAsync(browser.Request(ClientUrl));
        (await browser.OpenAsync(id)).AssertOk()
            .AssertJsonPath("client.id", ClientUrl)
            .AssertJsonPath("client.name", "Agent")
            .AssertJsonPath("client.host", "client.example.com")
            .AssertJsonPath("client.is_self_registered", true);

        var tokens = await browser.SignInAsync(ClientUrl);
        Assert.Equal(1, app.Metadata.Requests);
        (await app.OrdersAsync(tokens.JsonPath("access_token"))).AssertOk().AssertJsonPath("client", ClientUrl);
        app.Metadata.Documents.Clear();
        (await app.RefreshAsync(ClientUrl, tokens.JsonPath("refresh_token")!)).AssertOk();

        Assert.True(await app.UseAsync<IOAuthClients, bool>(clients => clients.RevokeAsync(ClientUrl, OAuthTestApp.Token)));
        (await app.OrdersAsync(tokens.JsonPath("access_token"))).AssertUnauthorized();
        (await browser.AuthorizeAsync(browser.Request(ClientUrl))).AssertBadRequest();
    }

    [Fact]
    public async Task MetadataDocumentClientCanOmitRedirectUriThroughConsentAndToken()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        Serve(app);
        var browser = new OAuthBrowser(app);
        var omittedRequest = browser.Request(ClientUrl);
        omittedRequest["redirect_uri"] = null;

        var id = await browser.BeginAsync(omittedRequest);
        (await browser.OpenAsync(id)).AssertOk()
            .AssertJsonPath("client.id", ClientUrl)
            .AssertJsonPath("client.redirect_host", "client.example.com");
        var approved = (await browser.DecideAsync(id)).AssertOk().JsonPath("redirect_to")!;
        Assert.StartsWith(OAuthBrowser.Callback + "?code=", approved, StringComparison.Ordinal);

        var omittedTokenForm = browser.CodeForm(ClientUrl, OAuthBrowser.Query(approved)["code"]);
        omittedTokenForm.Remove("redirect_uri");
        var tokens = (await app.TokenAsync(omittedTokenForm)).AssertOk();
        (await app.OrdersAsync(tokens.JsonPath("access_token"))).AssertOk().AssertJsonPath("client", ClientUrl);

        var secondCode = await browser.GetCodeAsync(omittedRequest);
        (await browser.RedeemAsync(ClientUrl, secondCode)).AssertOk();

        var thirdCode = await browser.GetCodeAsync(omittedRequest);
        var mismatchedForm = browser.CodeForm(ClientUrl, thirdCode);
        mismatchedForm["redirect_uri"] = "https://client.example.com/other";
        (await app.TokenAsync(mismatchedForm)).AssertBadRequest().AssertJsonPath("error", "invalid_grant");

        var denied = (await browser.DecideAsync(await browser.BeginAsync(omittedRequest), "deny")).AssertOk().JsonPath("redirect_to")!;
        Assert.StartsWith(OAuthBrowser.Callback + "?", denied, StringComparison.Ordinal);
        Assert.Equal("access_denied", OAuthBrowser.Query(denied)["error"]);
    }

    [Fact]
    public async Task HangingDocumentsOfOneAddressDoNotLockOutAnother()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        Serve(app);
        app.Metadata.Hang(url => url.AbsoluteUri != ClientUrl);
        var browser = new OAuthBrowser(app);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(OAuthTestApp.Token);
        var attack = Enumerable.Range(0, 60)
            .Select(index => AuthorizeFromAsync("192.0.2.1", $"https://client.example.com/hang/{index}", stop.Token)).ToArray();
        await Task.WhenAny(Task.WhenAll(attack), Task.Delay(TimeSpan.FromMilliseconds(500), OAuthTestApp.Token));

        var answer = await AuthorizeFromAsync("192.0.2.2", ClientUrl, OAuthTestApp.Token).WaitAsync(TimeSpan.FromSeconds(3), OAuthTestApp.Token);

        answer.AssertStatus(302);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.WhenAll(attack));

        Task<TestResponse> AuthorizeFromAsync(string address, string client, CancellationToken cancellationToken) =>
            app.Http.WithHeader("X-Forwarded-For", address)
                .GetAsync("/oauth/authorize" + QueryString.Create(browser.Request(client)), cancellationToken);
    }

    [Fact]
    public async Task DocumentWithoutRefreshGrantGetsNoRefreshToken()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        Serve(app);
        (await new OAuthBrowser(app).SignInAsync(ClientUrl)).AssertJsonMissingPath("refresh_token");
    }

    [Fact]
    public async Task ErrorsOfSelfRegisteredClientsNeverRedirect()
    {
        var app = await OAuthTestApp.StartAsync(options => options.SelfRegisteredScopes = ["orders:read"]);
        await using var appLifetime = app.ConfigureAwait(true);
        Serve(app);
        var browser = new OAuthBrowser(app);
        (await browser.AuthorizeAsync(browser.Request(ClientUrl, "orders:write"))).AssertBadRequest()
            .AssertHeaderMissing("Location").AssertJsonPath("error", "invalid_scope");
        var stranger = browser.Request(ClientUrl);
        stranger["redirect_uri"] = "https://evil.example.com/callback";
        (await browser.AuthorizeAsync(stranger)).AssertBadRequest();
    }

    [Fact]
    public async Task HostFilterAndSwitchBlockMetadataDocuments()
    {
        var app = await OAuthTestApp.StartAsync(options => options.AllowClientHost = host => host == "good.example.com");
        await using var appLifetime = app.ConfigureAwait(true);
        Serve(app);
        var browser = new OAuthBrowser(app);
        (await browser.AuthorizeAsync(browser.Request(ClientUrl))).AssertBadRequest().AssertJsonPath("error", "invalid_client");
        Assert.Equal(0, app.Metadata.Requests);

        var off = await OAuthTestApp.StartAsync(options => options.ClientIdMetadataDocuments = false);
        await using var offLifetime = off.ConfigureAwait(true);
        Serve(off);
        var other = new OAuthBrowser(off);
        (await other.AuthorizeAsync(other.Request(ClientUrl))).AssertBadRequest();
        Assert.Equal(0, off.Metadata.Requests);
    }

    [Fact]
    public async Task RegistrationIsOffByDefault()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        (await RegisterAsync(app, """{"client_name":"Agent","redirect_uris":["https://client.example.com/callback"]}""")).AssertNotFound();
    }

    [Fact]
    public async Task RegisteredClientsWorkWithLimitedRights()
    {
        var app = await OAuthTestApp.StartAsync(options =>
        {
            options.DynamicClientRegistration = true;
            options.SelfRegisteredScopes = ["orders:read"];
        });
        await using var appLifetime = app.ConfigureAwait(true);
        var open = (await RegisterAsync(app, """
            {
              "client_name": "Agent", "redirect_uris": ["https://client.example.com/callback"], "token_endpoint_auth_method": "none",
              "grant_types": ["authorization_code", "refresh_token"], "scope": "orders:read orders:write"
            }
            """)).AssertCreated().AssertHeader("Cache-Control", "no-store")
            .AssertJsonPath("scope", "orders:read").AssertJsonPath("token_endpoint_auth_method", "none").AssertJsonMissingPath("client_secret");
        (await new OAuthBrowser(app).SignInAsync(open.JsonPath("client_id")!)).AssertJsonPath("scope", "orders:read");

        var secret = (await RegisterAsync(app, """{"client_name":"Agent","redirect_uris":["http://localhost/callback"]}"""))
            .AssertCreated().AssertJsonPath("token_endpoint_auth_method", "client_secret_basic").AssertJsonPath("client_secret_expires_at", 0);
        (await app.IntrospectAsync(secret.JsonPath("client_id")!, secret.JsonPath("client_secret")!, "any")).AssertUnauthorized();
    }

    [Theory]
    [InlineData("[]", "invalid_client_metadata")]
    [InlineData("{", "invalid_request")]
    [InlineData("""{"client_name":"A"}""", "invalid_redirect_uri")]
    [InlineData("""{"client_name":"A","redirect_uris":["http://client.example.com/"]}""", "invalid_redirect_uri")]
    [InlineData("""{"client_name":"A","redirect_uris":["com.example.app:/callback"]}""", "invalid_redirect_uri")]
    [InlineData("""{"client_name":"A","redirect_uris":["javascript:alert(1)"]}""", "invalid_redirect_uri")]
    [InlineData("""{"redirect_uris":["https://a.example.com/"]}""", "invalid_client_metadata")]
    [InlineData("""{"client_name":"A","redirect_uris":["https://a.example.com/"],"grant_types":["client_credentials"]}""", "invalid_client_metadata")]
    [InlineData("""{"client_name":"A","redirect_uris":["https://a.example.com/"],"grant_types":["authorization_code","password"]}""", "invalid_client_metadata")]
    [InlineData("""{"client_name":"A","redirect_uris":["https://a.example.com/"],"response_types":["token"]}""", "invalid_client_metadata")]
    [InlineData("""{"client_name":"A","redirect_uris":["https://a.example.com/"],"token_endpoint_auth_method":"private_key_jwt"}""", "invalid_client_metadata")]
    [InlineData("""{"client_name":"A","redirect_uris":["https://a.example.com/"],"token_endpoint_auth_method":1}""", "invalid_client_metadata")]
    [InlineData("""{"client_name":"A","redirect_uris":["https://a.example.com/"],"response_types":[]}""", "invalid_client_metadata")]
    [InlineData("""{"client_name":"A","redirect_uris":["https://a.example.com/"],"grant_types":["refresh_token"]}""", "invalid_client_metadata")]
    [InlineData("""{"client_name":" ","redirect_uris":["https://a.example.com/"]}""", "invalid_client_metadata")]
    [InlineData("""{"client_name":"A","redirect_uris":[]}""", "invalid_redirect_uri")]
    [InlineData("""{"client_name":"\ud800","redirect_uris":["https://a.example.com/"]}""", "invalid_client_metadata")]
    [InlineData("""{"client_name":"A","redirect_uris":["https://a.example.com/\ud800"]}""", "invalid_redirect_uri")]
    [InlineData("""{"client_name":"A","redirect_uris":["https://a.example.com/"],"scope":"\ud800"}""", "invalid_client_metadata")]
    [InlineData("""{"client_name":"A","redirect_uris":["https://a.example.com/"],"token_endpoint_auth_method":"\ud800"}""", "invalid_client_metadata")]
    [InlineData("""{"client_nam\ud800":"B","client_name":"A","redirect_uris":["https://a.example.com/"],"grant_types":["\ud800"]}""", "invalid_client_metadata")]
    [InlineData("""{"client_name":"A","redirect_uris":["http://127.0.0.1:99999/cb"]}""", "invalid_redirect_uri")]
    public async Task InvalidRegistrationsAreRefused(string body, string error)
    {
        var app = await OAuthTestApp.StartAsync(options => options.DynamicClientRegistration = true);
        await using var appLifetime = app.ConfigureAwait(true);
        (await RegisterAsync(app, body)).AssertBadRequest().AssertJsonPath("error", error);
    }

    [Fact]
    public async Task OversizedMetadataIsRefused()
    {
        var app = await OAuthTestApp.StartAsync(options => options.DynamicClientRegistration = true);
        await using var appLifetime = app.ConfigureAwait(true);
        var addresses = string.Join(',', Enumerable.Range(0, 21).Select(index => $"\"https://a.example.com/{index}\""));
        (await RegisterAsync(app, $$"""{"client_name":"A","redirect_uris":[{{addresses}}]}""")).AssertBadRequest();
        (await RegisterAsync(app, $$"""{"client_name":"{{new string('n', 201)}}","redirect_uris":["https://a.example.com/"]}""")).AssertBadRequest();
    }

    private static void Serve(OAuthTestApp app, string extra = "") => app.Metadata.Documents[ClientUrl] =
        $$"""{"client_id": "{{ClientUrl}}", "client_name": "Agent", "redirect_uris": ["{{OAuthBrowser.Callback}}"]{{extra}}}""";

    private static async Task<TestResponse> RegisterAsync(OAuthTestApp app, string body)
    {
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        return await app.Http.SendAsync(HttpMethod.Post, "/oauth/register", content, OAuthTestApp.Token).ConfigureAwait(false);
    }
}
