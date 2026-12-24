using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.OAuth;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Feature.OAuth;

/// <summary>Uses an issuer with a path like a real client: it follows the metadata and then calls the API.</summary>
public sealed class IssuerPathTests
{
    private const string Prefix = "/tenant";
    private const string Issuer = OAuthTestApp.Issuer + Prefix;
    private const string Api = Issuer + "/api";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EveryAdvertisedUrlAndTheApiWork(bool behindProxy)
    {
        var app = await OAuthTestApp.StartAsync(options =>
        {
            options.Issuer = Issuer;
            options.DynamicClientRegistration = true;
            options.Resource(Api);
        });
        await using var appLifetime = app.ConfigureAwait(true);
        var client = await app.CreatePublicClientAsync();
        var (id, secret) = await app.CreateServiceClientAsync();
        var metadata = (await SendAsync(app, behindProxy, HttpMethod.Get, OAuthTestApp.Issuer + "/.well-known/oauth-authorization-server" + Prefix))
            .AssertOk().AssertJsonPath("issuer", Issuer);

        var request = new OAuthBrowser(app).Request(client);
        request["resource"] = Api;
        var authorize = metadata.JsonPath("authorization_endpoint") + QueryString.Create(request);
        var consent = (await SendAsync(app, behindProxy, HttpMethod.Get, authorize)).AssertStatus(302).Header("Location");
        Assert.StartsWith(OAuthTestApp.Consent, consent, StringComparison.Ordinal);
        (await SendAsync(app, behindProxy, HttpMethod.Get, metadata.JsonPath("jwks_uri")!)).AssertOk();
        using var registration = new StringContent(
            $$"""{"client_name":"Agent","redirect_uris":["{{OAuthBrowser.Callback}}"]}""", Encoding.UTF8, "application/json");
        (await SendAsync(app, behindProxy, HttpMethod.Post, metadata.JsonPath("registration_endpoint")!, registration)).AssertCreated();

        var token = (await FormAsync("token_endpoint", ("grant_type", "client_credentials"), ("scope", "orders:read"), ("resource", Api))).AssertOk().JsonPath("access_token")!;
        (await FormAsync("introspection_endpoint", ("token", token))).AssertOk().AssertJsonPath("active", true).AssertJsonPath("aud", Api);
        (await SendAsync(app, behindProxy, HttpMethod.Get, Api + "/orders", token: token)).AssertOk().AssertJsonPath("client", id);
        (await SendAsync(app, behindProxy, HttpMethod.Get, OAuthTestApp.Issuer + "/files/list", token: token)).AssertUnauthorized();
        (await FormAsync("revocation_endpoint", ("token", token))).AssertOk();
        (await SendAsync(app, behindProxy, HttpMethod.Get, Api + "/orders", token: token)).AssertUnauthorized();

        async Task<TestResponse> FormAsync(string endpoint, params (string Name, string Value)[] fields)
        {
            using var form = new FormUrlEncodedContent(
                fields.Append(("client_id", id)).Append(("client_secret", secret)).ToDictionary(field => field.Item1, field => field.Item2, StringComparer.Ordinal));
            return await SendAsync(app, behindProxy, HttpMethod.Post, metadata.JsonPath(endpoint)!, form).ConfigureAwait(false);
        }
    }

    /// <summary>Sends a request to a public URL. The proxy removes the prefix and forwards it in a header.</summary>
    private static Task<TestResponse> SendAsync(
        OAuthTestApp app, bool behindProxy, HttpMethod method, string url, HttpContent? content = null, string? token = null)
    {
        var path = new Uri(url).PathAndQuery;
        var http = token is null ? app.Http : app.Http.WithBearerToken(token);
        if (behindProxy && path.StartsWith(Prefix + "/", StringComparison.Ordinal))
            (http, path) = (http.WithHeader("X-Forwarded-Prefix", Prefix), path[Prefix.Length..]);
        return http.SendAsync(method, path, content, OAuthTestApp.Token);
    }
}
