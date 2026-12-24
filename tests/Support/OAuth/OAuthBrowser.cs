using Larasharp.Framework.OAuth;
using Larasharp.Framework.OAuth.Consent;
using Larasharp.Framework.Testing;
using Microsoft.AspNetCore.WebUtilities;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Support.OAuth;

/// <summary>Acts as one browser with its own cookie, as the consent page, and as the client application.</summary>
internal sealed class OAuthBrowser(OAuthTestApp app)
{
    internal const string Callback = "https://client.example.com/callback";
    private string? cookie;

    internal string Verifier { get; } = OpaqueToken.Create();

    internal string Challenge => Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(Verifier)));

    /// <summary>Lists the parameters of a valid authorization request, which a test can change.</summary>
    internal Dictionary<string, string?> Request(string clientId, string? scope = "orders:read") => new(StringComparer.Ordinal)
    {
        ["client_id"] = clientId,
        ["response_type"] = "code",
        ["redirect_uri"] = Callback,
        ["scope"] = scope,
        ["state"] = "state-1",
        ["code_challenge"] = Challenge,
        ["code_challenge_method"] = "S256",
        ["resource"] = OAuthTestApp.Api,
    };

    internal async Task<TestResponse> AuthorizeAsync(IEnumerable<KeyValuePair<string, string?>> parameters)
    {
        var query = QueryHelpers.AddQueryString("/oauth/authorize", parameters.Where(pair => pair.Value is not null));
        var response = await WithCookie(app.Http).GetAsync(query, OAuthTestApp.Token).ConfigureAwait(false);
        if (response.Header("Set-Cookie") is { } header && header.StartsWith(BrowserBinding.CookieName, StringComparison.Ordinal))
            cookie = header.Split(';')[0];
        return response;
    }

    /// <summary>Starts an authorization and returns the ID that the consent page receives.</summary>
    internal async Task<string> BeginAsync(IEnumerable<KeyValuePair<string, string?>> parameters)
    {
        var response = await AuthorizeAsync(parameters).ConfigureAwait(false);
        response.AssertStatus(302);
        var target = response.Header("Location")!;
        Assert.StartsWith(OAuthTestApp.Consent + "?request=", target, StringComparison.Ordinal);
        return Query(target)["request"];
    }

    internal Task<TestResponse> OpenAsync(string id, string user = "alice") =>
        WithCookie(app.Http).ActingAs(user).GetAsync($"/oauth/requests/{id}", OAuthTestApp.Token);

    internal async Task<TestResponse> DecideAsync(string id, string decision = "approve", string user = "alice")
    {
        var opened = await OpenAsync(id, user).ConfigureAwait(false);
        return await SendDecisionAsync(id, opened.AssertOk().JsonPath("approval_token"), decision, user).ConfigureAwait(false);
    }

    internal Task<TestResponse> SendDecisionAsync(string id, string? token, string decision = "approve", string user = "alice", string? origin = null)
    {
        var http = WithCookie(app.Http).ActingAs(user);
        if (origin is not null)
            http = http.WithHeader("Origin", origin);
        return http.PostJsonAsync(
            $"/oauth/requests/{id}/{decision}",
            new Dictionary<string, string?>(StringComparer.Ordinal) { ["approval_token"] = token },
            OAuthTestApp.Token);
    }

    /// <summary>Approves a request with a body that the test wrote itself.</summary>
    internal async Task<TestResponse> SendRawDecisionAsync(string id, string body)
    {
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        return await WithCookie(app.Http).ActingAs("alice")
            .SendAsync(HttpMethod.Post, $"/oauth/requests/{id}/approve", content, OAuthTestApp.Token).ConfigureAwait(false);
    }

    /// <summary>Runs the whole authorization and returns the code that the client receives.</summary>
    internal async Task<string> GetCodeAsync(IEnumerable<KeyValuePair<string, string?>> parameters, string user = "alice")
    {
        var id = await BeginAsync(parameters).ConfigureAwait(false);
        var decided = await DecideAsync(id, user: user).ConfigureAwait(false);
        return Query(decided.AssertOk().JsonPath("redirect_to")!)["code"];
    }

    internal async Task<TestResponse> RedeemAsync(string clientId, string code) =>
        await app.TokenAsync(CodeForm(clientId, code)).ConfigureAwait(false);

    internal Dictionary<string, string> CodeForm(string clientId, string code) => new(StringComparer.Ordinal)
    {
        ["grant_type"] = "authorization_code",
        ["client_id"] = clientId,
        ["code"] = code,
        ["code_verifier"] = Verifier,
        ["redirect_uri"] = Callback,
        ["resource"] = OAuthTestApp.Api,
    };

    /// <summary>Signs a user in to a client and returns the token response.</summary>
    internal async Task<TestResponse> SignInAsync(string clientId, string? scope = "orders:read") =>
        (await RedeemAsync(clientId, await GetCodeAsync(Request(clientId, scope)).ConfigureAwait(false)).ConfigureAwait(false)).AssertOk();

    internal static Dictionary<string, string> Query(string url) =>
        QueryHelpers.ParseQuery(new Uri(url).Query).ToDictionary(pair => pair.Key, pair => pair.Value.ToString(), StringComparer.Ordinal);

    private TestClient WithCookie(TestClient http) => cookie is null ? http : http.WithHeader("Cookie", cookie);
}
