using Larasharp.Framework.OAuth;
using Larasharp.Tests.Support.OAuth;
using Xunit;

namespace Larasharp.Tests.Feature.OAuth;

public sealed class OAuthRateLimitTests
{
    [Fact]
    public async Task IntrospectionNeverBlocksTokenRequests()
    {
        var app = await OAuthTestApp.StartAsync(options => options.RequestsPerMinute = 3);
        await using var appLifetime = app.ConfigureAwait(true);
        var (id, secret) = await app.CreateServiceClientAsync();
        for (var attempt = 0; attempt < 6; attempt++)
            await app.IntrospectAsync(id, secret, "any");
        (await app.TokenAsync([new("grant_type", "client_credentials"), new("client_id", id), new("client_secret", secret)])).AssertOk();
    }

    [Fact]
    public async Task TokenEndpointIsLimitedOnItsOwn()
    {
        var app = await OAuthTestApp.StartAsync(options => options.RequestsPerMinute = 3);
        await using var appLifetime = app.ConfigureAwait(true);
        for (var attempt = 0; attempt < 3; attempt++)
            (await app.TokenAsync([new("client_id", "guess")])).AssertUnauthorized();
        (await app.TokenAsync([new("client_id", "guess")])).AssertStatus(429);
        (await app.Http.GetAsync("/oauth/jwks", OAuthTestApp.Token)).AssertOk();
        (await app.Http.GetAsync("/oauth/authorize", OAuthTestApp.Token)).AssertBadRequest();
    }

    [Fact]
    public async Task EachClientHasItsOwnIntrospectionLimit()
    {
        var (app, (first, firstSecret), (second, secondSecret)) = await StartWithTwoClientsAsync(introspections: 2);
        await using var appLifetime = app.ConfigureAwait(true);
        for (var attempt = 0; attempt < 2; attempt++)
            (await app.IntrospectAsync(first, firstSecret, "any")).AssertOk();
        (await app.IntrospectAsync(first, firstSecret, "any")).AssertStatus(429).AssertHeader("X-RateLimit-Limit", "2");
        (await app.IntrospectAsync(first, "wrong", "any")).AssertUnauthorized();
        (await app.IntrospectAsync(second, secondSecret, "any")).AssertOk();
        app.Time.Advance(TimeSpan.FromMinutes(1));
        (await app.IntrospectAsync(first, firstSecret, "any")).AssertOk();
    }

    [Fact]
    public async Task RefusedClientLeavesTheLimitOfItsAddressToOthers()
    {
        var (app, (busy, busySecret), (other, otherSecret)) = await StartWithTwoClientsAsync(introspections: 1);
        await using var appLifetime = app.ConfigureAwait(true);
        (await app.IntrospectAsync(busy, busySecret, "any")).AssertOk();
        for (var attempt = 0; attempt < 15; attempt++)
            (await app.IntrospectAsync(busy, busySecret, "any")).AssertStatus(429).AssertHeader("X-RateLimit-Limit", "1");

        (await app.IntrospectAsync(other, otherSecret, "any")).AssertOk();
        for (var attempt = 0; attempt < 8; attempt++)
            (await app.IntrospectAsync(busy, "wrong", "any")).AssertUnauthorized();
        (await app.IntrospectAsync(busy, "wrong", "any")).AssertStatus(429).AssertHeader("X-RateLimit-Limit", "10");
    }

    [Fact]
    public async Task GuessedIntrospectionCredentialsAreLimitedByAddress()
    {
        var app = await OAuthTestApp.StartAsync(options => options.IntrospectionsPerMinute = 1);
        await using var appLifetime = app.ConfigureAwait(true);
        for (var attempt = 0; attempt < 10; attempt++)
            (await app.IntrospectAsync("guess", "guess", "any")).AssertUnauthorized();
        (await app.IntrospectAsync("guess", "guess", "any")).AssertStatus(429);
    }

    [Fact]
    public async Task RegistrationHasTheStrictestLimit()
    {
        var app = await OAuthTestApp.StartAsync(options =>
        {
            options.DynamicClientRegistration = true;
            options.RegistrationsPerMinute = new OAuthOptions().RegistrationsPerMinute;
        });
        await using var appLifetime = app.ConfigureAwait(true);
        for (var attempt = 0; attempt < 5; attempt++)
            (await app.FormAsync("/oauth/register", [])).AssertBadRequest();
        (await app.FormAsync("/oauth/register", [])).AssertStatus(429);
        (await app.TokenAsync([new("client_id", "guess")])).AssertUnauthorized();
    }

    private static async Task<(OAuthTestApp App, (string Id, string Secret) First, (string Id, string Secret) Second)> StartWithTwoClientsAsync(
        int introspections)
    {
        var app = await OAuthTestApp.StartAsync(options => options.IntrospectionsPerMinute = introspections).ConfigureAwait(false);
        return (app, await app.CreateServiceClientAsync().ConfigureAwait(false), await app.CreateServiceClientAsync().ConfigureAwait(false));
    }
}
