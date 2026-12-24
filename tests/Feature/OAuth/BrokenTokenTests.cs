using Larasharp.Framework.Authentication;
using Larasharp.Framework.OAuth.Tokens;
using Larasharp.Tests.Support.Authentication;
using Larasharp.Tests.Support.Bootstrap;
using Larasharp.Tests.Support.OAuth;
using Xunit;

namespace Larasharp.Tests.Feature.OAuth;

public sealed class BrokenTokenTests
{
    [Fact]
    public async Task TokenWithBrokenAlgorithmNeedsNoSignatureToBeRefused()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        foreach (var path in new[] { "/api/orders", "/api/profile", "/api/shared", "/internal/account" })
            (await app.OrdersAsync("eyJhbGciOiJcdWQ4MDAifQ.e30.AA", path)).AssertUnauthorized();
    }

    [Theory]
    [MemberData(nameof(BrokenJwt.Variants), MemberType = typeof(BrokenJwt))]
    public async Task SignedTokenWithALoneSurrogateIsRefusedEverywhere(string part, string name, string value)
    {
        var app = await OAuthTestApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        var keys = app.Web.Services.GetRequiredService<SigningKeys>();
        var access = BrokenJwt.Create(keys.Algorithm, keys.Active, "at+jwt", part, name, value);
        var session = BrokenJwt.Create(
            JwtAlgorithm.HS256, JwtSigningKey.FromSymmetric(JourneyState.JwtSecret), "JWT", part, name, value);

        (await app.OrdersAsync(access)).AssertUnauthorized();
        (await app.OrdersAsync(access, "/api/profile")).AssertUnauthorized();
        (await app.OrdersAsync(session, "/internal/account")).AssertUnauthorized();
        var (id, secret) = await app.CreateServiceClientAsync();
        (await app.IntrospectAsync(id, secret, access)).AssertOk().AssertJsonPath("active", false);
    }
}
