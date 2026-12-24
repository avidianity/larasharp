using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.OAuth;
using Larasharp.Framework.OAuth.Commands;
using Larasharp.Framework.OAuth.Contracts;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Integration.Database;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Database;
using Larasharp.Tests.Support.OAuth;
using Xunit;

namespace Larasharp.Tests.Integration.OAuth;

/// <summary>Runs the stateful parts of the protocol on every supported database, where only its locking protects them.</summary>
[Trait("Category", "Integration")]
public sealed class OAuthDatabaseTests
{
    private const string Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.";
    private const int Contenders = 8;
    private static readonly string[] Tables = ["oauth_requests", "oauth_grants", "oauth_codes", "oauth_refresh_tokens"];

    [Theory(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = Skip)]
    [InlineData("pgsql")]
    [InlineData("sqlite")]
    public Task CodeIsRedeemedOnceUnderContention(string driver) => RunAsync(driver, async servers =>
    {
        var client = await servers[0].CreatePublicClientAsync().ConfigureAwait(false);
        var browser = new OAuthBrowser(servers[0]);
        var code = await browser.GetCodeAsync(browser.Request(client)).ConfigureAwait(false);

        await ContendAsync(servers, server => server.TokenAsync(browser.CodeForm(client, code))).ConfigureAwait(false);
    });

    [Theory(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = Skip)]
    [InlineData("pgsql")]
    [InlineData("sqlite")]
    public Task RefreshTokenIsRotatedOnceUnderContention(string driver) => RunAsync(driver, async servers =>
    {
        var client = await servers[0].CreatePublicClientAsync().ConfigureAwait(false);
        var tokens = await new OAuthBrowser(servers[0]).SignInAsync(client).ConfigureAwait(false);

        await ContendAsync(servers, server => server.RefreshAsync(client, tokens.JsonPath("refresh_token")!)).ConfigureAwait(false);
    });

    [Theory(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = Skip)]
    [InlineData("pgsql")]
    [InlineData("sqlite")]
    public Task RequestIsApprovedOnceUnderContention(string driver) => RunAsync(driver, async servers =>
    {
        var app = servers[0];
        var browser = new OAuthBrowser(app);
        var id = await browser.BeginAsync(browser.Request(await app.CreatePublicClientAsync().ConfigureAwait(false))).ConfigureAwait(false);
        var token = (await browser.OpenAsync(id).ConfigureAwait(false)).AssertOk().JsonPath("approval_token");

        var decisions = await ConcurrencyHarness.RunContendedAsync(
            Contenders, _ => browser.SendDecisionAsync(id, token), OAuthTestApp.Token).ConfigureAwait(false);

        Assert.Single(decisions, decision => decision.Status == 200);
        Assert.Equal(Contenders - 1, decisions.Count(decision => decision.Status == 404));
    });

    [Theory(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = Skip)]
    [InlineData("pgsql")]
    [InlineData("sqlite")]
    public Task ClientsConsentsAndRevocationsPersist(string driver) => RunAsync(driver, async servers =>
    {
        var app = servers[0];
        var created = await app.CreateClientAsync(new NewOAuthClient("Portal")
        {
            RedirectUris = [OAuthBrowser.Callback, "com.example.portal:/callback"],
            Scopes = ["orders:read"],
            IsFirstParty = true,
        }).ConfigureAwait(false);
        var found = await app.UseAsync<IOAuthClients, OAuthClient?>(clients => clients.FindAsync(created.Client.Id, OAuthTestApp.Token)).ConfigureAwait(false);
        Assert.Equivalent(created.Client, found, strict: true);

        var client = await app.CreatePublicClientAsync().ConfigureAwait(false);
        var tokens = await new OAuthBrowser(app).SignInAsync(client).ConfigureAwait(false);
        Assert.Equal(2, (await app.UseAsync<IOAuthClients, IReadOnlyList<OAuthClient>>(clients => clients.ListAsync(OAuthTestApp.Token)).ConfigureAwait(false)).Count);
        var consent = Assert.Single(await app.UseAsync<IOAuthConsents, IReadOnlyList<OAuthConsent>>(consents =>
            consents.ListAsync("alice", OAuthTestApp.Token)).ConfigureAwait(false));
        Assert.Equal(app.Time.GetUtcNow(), consent.GrantedAt);

        await app.UseAsync<IOAuthConsents, bool>(async consents =>
        {
            await consents.RevokeAsync("alice", client, OAuthTestApp.Token).ConfigureAwait(false);
            await consents.RevokeAllAsync("alice", OAuthTestApp.Token).ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);
        (await app.OrdersAsync(tokens.JsonPath("access_token")).ConfigureAwait(false)).AssertUnauthorized();
        Assert.True(await app.UseAsync<IOAuthClients, bool>(clients => clients.RevokeAsync(client, OAuthTestApp.Token)).ConfigureAwait(false));
        Assert.True(await app.UseAsync<IOAuthClients, bool>(clients => clients.RevokeAsync("https://agent.example.com/client", OAuthTestApp.Token)).ConfigureAwait(false));
    });

    [Theory(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = Skip)]
    [InlineData("pgsql")]
    [InlineData("sqlite")]
    public Task PurgeKeepsLiveRowsAndDeletesExpiredOnes(string driver) => RunAsync(driver, async servers =>
    {
        var app = servers[0];
        var client = await app.CreatePublicClientAsync().ConfigureAwait(false);
        var browser = new OAuthBrowser(app);
        await browser.BeginAsync(browser.Request(client)).ConfigureAwait(false);
        var tokens = await browser.SignInAsync(client).ConfigureAwait(false);

        await PurgeAsync(app).ConfigureAwait(false);
        Assert.Equal("1 1 1 1", await CountAsync(app).ConfigureAwait(false));
        var refreshed = (await app.RefreshAsync(client, tokens.JsonPath("refresh_token")!).ConfigureAwait(false)).AssertOk();

        app.Time.Advance(TimeSpan.FromDays(2));
        await PurgeAsync(app).ConfigureAwait(false);
        Assert.Equal("0 1 1 2", await CountAsync(app).ConfigureAwait(false));
        (await app.RefreshAsync(client, refreshed.JsonPath("refresh_token")!).ConfigureAwait(false)).AssertOk();

        app.Time.Advance(TimeSpan.FromDays(40));
        await PurgeAsync(app).ConfigureAwait(false);
        Assert.Equal("0 0 0 0", await CountAsync(app).ConfigureAwait(false));
    });

    [Theory(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = Skip)]
    [InlineData("pgsql")]
    [InlineData("sqlite")]
    public Task PurgeFollowsTheLastUseOfAClient(string driver) => RunAsync(driver, async servers =>
    {
        var (app, browser) = (servers[0], new OAuthBrowser(servers[0]));
        var idle = await RegisterAsync(app).ConfigureAwait(false);
        var active = await RegisterAsync(app).ConfigureAwait(false);
        var pending = await RegisterAsync(app).ConfigureAwait(false);
        var own = await app.CreatePublicClientAsync().ConfigureAwait(false);
        await browser.SignInAsync(idle).ConfigureAwait(false);
        var tokens = await browser.SignInAsync(active).ConfigureAwait(false);

        app.Time.Advance(TimeSpan.FromDays(20));
        tokens = (await app.RefreshAsync(active, tokens.JsonPath("refresh_token")!).ConfigureAwait(false)).AssertOk();
        app.Time.Advance(TimeSpan.FromDays(12));
        var request = await browser.BeginAsync(browser.Request(pending)).ConfigureAwait(false);
        await PurgeAsync(app).ConfigureAwait(false);

        Assert.Equal([active, pending, own], await RemainingAsync(app, idle, active, pending, own).ConfigureAwait(false));
        var consents = await app.UseAsync<IOAuthConsents, IReadOnlyList<OAuthConsent>>(store =>
            store.ListAsync("alice", OAuthTestApp.Token)).ConfigureAwait(false);
        Assert.Equal(active, Assert.Single(consents).ClientId);
        (await browser.DecideAsync(request).ConfigureAwait(false)).AssertOk();
        (await app.RefreshAsync(active, tokens.JsonPath("refresh_token")!).ConfigureAwait(false)).AssertOk();
    });

    [Theory(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = Skip)]
    [InlineData("pgsql")]
    [InlineData("sqlite")]
    public Task TextThatPostgreSqlCannotStoreIsRefused(string driver) => RunAsync(driver, async servers =>
    {
        var browser = new OAuthBrowser(servers[0]);
        var request = browser.Request(await servers[0].CreatePublicClientAsync().ConfigureAwait(false));
        request["state"] = "a\0b";
        var target = (await browser.AuthorizeAsync(request).ConfigureAwait(false)).AssertStatus(302).Header("Location")!;
        Assert.Equal("invalid_request", OAuthBrowser.Query(target)["error"]);
        request["client_id"] = "x\0y";
        (await browser.AuthorizeAsync(request).ConfigureAwait(false)).AssertBadRequest().AssertJsonPath("error", "invalid_request");
        (await servers[0].IntrospectAsync("x%00y", "secret", "any").ConfigureAwait(false)).AssertUnauthorized();
    });

    private static async Task<string> RegisterAsync(OAuthTestApp app)
    {
        using var content = new StringContent(
            $$"""
            {
              "client_name": "Agent", "redirect_uris": ["{{OAuthBrowser.Callback}}"], "token_endpoint_auth_method": "none",
              "grant_types": ["authorization_code", "refresh_token"]
            }
            """, System.Text.Encoding.UTF8, "application/json");
        var response = await app.Http.SendAsync(HttpMethod.Post, "/oauth/register", content, OAuthTestApp.Token).ConfigureAwait(false);
        return response.AssertCreated().JsonPath("client_id")!;
    }

    private static async Task<List<string>> RemainingAsync(OAuthTestApp app, params string[] ids)
    {
        List<string> remaining = [];
        foreach (var id in ids)
        {
            if (await app.UseAsync<IOAuthClients, OAuthClient?>(clients => clients.FindAsync(id, OAuthTestApp.Token)).ConfigureAwait(false) is not null)
                remaining.Add(id);
        }

        return remaining;
    }

    /// <summary>Expects one winner. The losers reuse a consumed credential, so the winner loses its tokens too.</summary>
    private static async Task ContendAsync(OAuthTestApp[] servers, Func<OAuthTestApp, Task<TestResponse>> redeem)
    {
        var responses = await ConcurrencyHarness.RunContendedAsync(
            Contenders, index => redeem(servers[index % servers.Length]), OAuthTestApp.Token).ConfigureAwait(false);
        var winner = Assert.Single(responses, response => response.Status == 200);
        Assert.All(responses.Where(response => response != winner), response =>
            response.AssertBadRequest().AssertJsonPath("error", "invalid_grant"));
        foreach (var server in servers)
            (await server.OrdersAsync(winner.JsonPath("access_token")).ConfigureAwait(false)).AssertUnauthorized();
    }

    private static async Task PurgeAsync(OAuthTestApp app)
    {
        var runner = new ConsoleCommandRunner([typeof(OAuthPurgeCommand)]);
        var scope = app.Web.Services.CreateAsyncScope();
        await using var lifetime = scope.ConfigureAwait(false);
        var result = await runner.CallAsync("oauth:purge", [], scope.ServiceProvider, cancellationToken: OAuthTestApp.Token).ConfigureAwait(false);
        Assert.True(result.ExitCode == 0, result.Error);
    }

    private static Task<string> CountAsync(OAuthTestApp app) => app.UseAsync<IDatabaseConnection, string>(async connection =>
    {
        var prefix = connection.Driver.Name == "sqlite" ? string.Empty : "framework.";
        var counts = new List<long>();
        foreach (var table in Tables)
            counts.Add(await connection.ScalarAsync<long>(SqlQuery.Raw($"select count(*) from {prefix}{table}"), OAuthTestApp.Token).ConfigureAwait(false));
        return string.Join(' ', counts);
    });

    private static void AllowRegistration(OAuthOptions options) => options.DynamicClientRegistration = true;

    private static async Task RunAsync(string driver, Func<OAuthTestApp[], Task> test)
    {
        if (driver == "sqlite")
        {
            var app = await OAuthTestApp.StartAsync(AllowRegistration).ConfigureAwait(false);
            await using var lifetime = app.ConfigureAwait(false);
            await test([app]).ConfigureAwait(false);
            return;
        }

        await TemplateDatabase.RunFreshAsync(Environment.GetEnvironmentVariable("TEST_DATABASE_URL")!, async database =>
        {
            var first = await OAuthTestApp.StartAsync(AllowRegistration, database).ConfigureAwait(false);
            await using var firstLifetime = first.ConfigureAwait(false);
            var second = await OAuthTestApp.StartAsync(AllowRegistration, database, isInstalled: true).ConfigureAwait(false);
            await using var secondLifetime = second.ConfigureAwait(false);
            await test([first, second]).ConfigureAwait(false);
        }, OAuthTestApp.Token).ConfigureAwait(false);
    }
}
