using Larasharp.Framework.OAuth;
using Larasharp.Tests.Support.OAuth;
using Larasharp.Tests.Support.Tenancy;
using Microsoft.AspNetCore.WebUtilities;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Feature.Tenancy.OAuth;

/// <summary>Signs one user in to the authorization server on one host, and calls that server for a client.</summary>
internal sealed class TenantOAuthBrowser(TenancyWebApp app, string host)
{
    private const string User = "7";
    private readonly string verifier = OpaqueToken.Create();

    /// <summary>Gets the cookie that binds an authorization to this browser.</summary>
    internal string Cookie { get; private set; } = string.Empty;

    internal async Task<string> BeginAsync(string client, string path = "/api")
    {
        var (status, body, response) = await app.SendAsync("GET", host, QueryHelpers.AddQueryString("/oauth/authorize", new Dictionary<string, string?>
        {
            ["client_id"] = client,
            ["response_type"] = "code",
            ["redirect_uri"] = OAuthBrowser.Callback,
            ["scope"] = "orders:read",
            ["state"] = "state",
            ["code_challenge"] = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))),
            ["code_challenge_method"] = "S256",
            ["resource"] = $"https://{host}{path}",
        })).ConfigureAwait(false);
        Assert.True(status == 302, body);
        Cookie = response.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
        Assert.StartsWith($"https://{host}/consent?request=", response.Headers.Location!.AbsoluteUri, StringComparison.Ordinal);
        return OAuthBrowser.Query(response.Headers.Location.AbsoluteUri)["request"];
    }

    /// <summary>Opens a consent request on a host, and returns the status and the approval token.</summary>
    internal async Task<(int Status, string Token)> OpenAsync(string id, string? otherHost = null)
    {
        var (status, body, _) = await app.SendAsync(
            "GET", otherHost ?? host, "/oauth/requests/" + id, ("Cookie", Cookie), (TenancyWebApp.UserHeader, User)).ConfigureAwait(false);
        return (status, status == 200 ? Json(body, "approval_token") : body);
    }

    internal async Task<(int Status, string Body)> ApproveAsync(string id, string token, string? otherHost = null, string? origin = null)
    {
        using var content = JsonContent.Create(new Dictionary<string, string> { ["approval_token"] = token });
        var (status, body, _) = await app.SendAsync(
            "POST", otherHost ?? host, $"/oauth/requests/{id}/approve", content,
            ("Cookie", Cookie), (TenancyWebApp.UserHeader, User), ("Origin", origin ?? "https://" + (otherHost ?? host))).ConfigureAwait(false);
        return (status, body);
    }

    internal async Task<string> GetCodeAsync(string client, string path = "/api")
    {
        var id = await BeginAsync(client, path).ConfigureAwait(false);
        var (_, token) = await OpenAsync(id).ConfigureAwait(false);
        var (status, body) = await ApproveAsync(id, token).ConfigureAwait(false);
        Assert.True(status == 200, body);
        return OAuthBrowser.Query(Json(body, "redirect_to"))["code"];
    }

    internal async Task<(int Status, string Body)> RedeemAsync(string client, string code, string? otherHost = null) =>
        await PostAsync(otherHost ?? host, "/oauth/token", new()
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = client,
            ["code"] = code,
            ["code_verifier"] = verifier,
            ["redirect_uri"] = OAuthBrowser.Callback,
        }).ConfigureAwait(false);

    internal async Task<(string Access, string Refresh)> SignInAsync(string client, string path = "/api")
    {
        var (status, body) = await RedeemAsync(client, await GetCodeAsync(client, path).ConfigureAwait(false)).ConfigureAwait(false);
        Assert.True(status == 200, body);
        return (Json(body, "access_token"), Json(body, "refresh_token"));
    }

    internal static Task<(int Status, string Body)> RefreshAsync(TenancyWebApp app, string host, string client, string token) =>
        new TenantOAuthBrowser(app, host).PostAsync(host, "/oauth/token", new()
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = client,
            ["refresh_token"] = token,
        });

    internal async Task<(int Status, string Body)> PostAsync(string target, string path, Dictionary<string, string> form)
    {
        using var content = new FormUrlEncodedContent(form);
        var (status, body, _) = await app.SendAsync("POST", target, path, content).ConfigureAwait(false);
        return (status, body);
    }

    internal static string Json(string body, string name)
    {
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty(name).ToString();
    }
}
