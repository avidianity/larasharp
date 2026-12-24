using Larasharp.Framework.Testing;

namespace Larasharp.Tests.Support.OAuth;

/// <summary>Sends the back-channel requests of a client application.</summary>
internal static class OAuthCalls
{
    internal static Task<TestResponse> TokenAsync(this OAuthTestApp app, IEnumerable<KeyValuePair<string, string>> form, TestClient? http = null) =>
        app.FormAsync("/oauth/token", form, http);

    internal static async Task<TestResponse> FormAsync(
        this OAuthTestApp app, string path, IEnumerable<KeyValuePair<string, string>> form, TestClient? http = null)
    {
        using var content = new FormUrlEncodedContent(form);
        return await (http ?? app.Http).SendAsync(HttpMethod.Post, path, content, OAuthTestApp.Token).ConfigureAwait(false);
    }

    internal static Task<TestResponse> RefreshAsync(
        this OAuthTestApp app, string clientId, string refreshToken, params (string Name, string Value)[] extra)
    {
        var form = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = clientId,
            ["refresh_token"] = refreshToken,
        };
        foreach (var (name, value) in extra)
            form[name] = value;
        return app.TokenAsync(form);
    }

    internal static Task<TestResponse> OrdersAsync(this OAuthTestApp app, string? accessToken, string path = "/api/orders") =>
        (accessToken is null ? app.Http : app.Http.WithBearerToken(accessToken)).GetAsync(path, OAuthTestApp.Token);

    internal static Task<TestResponse> IntrospectAsync(this OAuthTestApp app, string clientId, string secret, string token) =>
        app.FormAsync("/oauth/introspect", [new("token", token)], app.Http.WithBasicAuth(clientId, secret));
}
