using System.Security.Claims;
using Larasharp.Framework.Authentication;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Authentication.Http;
using Larasharp.Framework.Authorization;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Support;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Http;
using Xunit;

namespace Larasharp.Tests.Feature.Authentication;

public sealed class AuthenticationFeatureTests
{
    private static readonly Secret SigningSecret = new("0123456789abcdef0123456789abcdef");
    private static CancellationToken Token => TestApi.Cancellation;

    [Theory]
    [InlineData(true, 503)]
    [InlineData(false, 500)]
    public async Task RevocationFailureNeverAuthenticatesTheRequest(bool outage, int status)
    {
        await using var app = CreateApp(new RecordingReportSink([]), cache: new FailingCache(outage));
        app.MapBroadcastingAuth();
        app.MapBroadcastingWebSockets();
        var client = await app.StartTestClientAsync(Token);
        var tokens = await IssueForAsync(app, new AuthUser("alice"));
        var signed = client.WithBearerToken(tokens.AccessToken);
        var response = await signed.GetJsonAsync("/v1/authentication-test/me", Token);
        response.AssertStatus(status);
        if (outage)
            response.AssertHeader("Retry-After", "1").AssertJsonPath("code", "service_unavailable");
        (await signed.PostJsonAsync("/v1/authentication-test/logout", null, Token)).AssertStatus(status);
        (await signed.PostJsonAsync("/broadcasting/auth", new { channel_name = "private-test", socket_id = "1.2" }, Token)).AssertStatus(status);
        (await signed.WithHeader("Connection", "Upgrade").WithHeader("Upgrade", "websocket")
            .WithHeader("Sec-WebSocket-Version", "13").WithHeader("Sec-WebSocket-Key", Convert.ToBase64String(Guid.NewGuid().ToByteArray()))
            .GetJsonAsync("/app/test", Token)).AssertStatus(status);
        if (outage)
        {
            using var scope = app.Services.CreateScope();
            var auth = scope.ServiceProvider.GetRequiredService<IAuthManager>();
            var error = await Assert.ThrowsAsync<Larasharp.Framework.Http.Exceptions.HttpException>(() =>
                auth.RefreshAsync(tokens.RefreshToken!, "jwt", Token));
            Assert.Equal(503, error.Status);
        }
    }

    private sealed class FailingCache(bool outage) : ICacheDriver
    {
        public StoreReach Reach => StoreReach.Process;

        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default) =>
            throw (outage ? (Exception)new TimeoutException("private") : new InvalidOperationException("bug"));
    }

    [Fact]
    public async Task EndToEndJwtAuthGateBridgeGuestMultiGuardRevocationAndActingAsWork()
    {
        var reportedExceptions = new List<Exception>();
        var sink = new RecordingReportSink(reportedExceptions);

        await using var app = CreateApp(sink);
        var client = await app.StartTestClientAsync(Token);

        var unauthJson = await client.GetJsonAsync("/v1/authentication-test/me", Token);
        unauthJson
            .AssertUnauthorized()
            .AssertJson()
            .AssertHeader("WWW-Authenticate", "Bearer")
            .AssertJsonPath("code", "unauthenticated");

        var unauthToon = await client.GetToonAsync("/v1/authentication-test/me", Token);
        unauthToon
            .AssertUnauthorized()
            .AssertToon()
            .AssertHeader("WWW-Authenticate", "Bearer")
            .AssertToonPath("code", "unauthenticated");

        Assert.DoesNotContain(reportedExceptions, ex => ex is AuthenticationException);

        var aliceTokens = await IssueForAsync(app, new AuthUser(
            "alice",
            AuthClaims: new Dictionary<string, string> { ["email"] = "alice@example.com", ["role"] = "admin" }));
        var bobTokens = await IssueForAsync(app, new AuthUser(
            "bob",
            AuthClaims: new Dictionary<string, string> { ["email"] = "bob@example.com" }));

        var aliceClient = client.WithBearerToken(aliceTokens.AccessToken);
        var bobClient = client.WithBearerToken(bobTokens.AccessToken);

        var me = await aliceClient.GetJsonAsync("/v1/authentication-test/me", Token);
        me
            .AssertOk()
            .AssertJson(new { id = "alice", sub = "alice", email = "alice@example.com", is_admin = true, auth_type = "jwt" });

        (await aliceClient.WithoutBearerToken().GetJsonAsync("/v1/authentication-test/me", Token))
            .AssertUnauthorized();

        (await aliceClient.PostJsonAsync("/v1/authentication-test/posts", null, Token))
            .AssertOk()
            .AssertJson(new { actor = "alice", allowed = true });

        (await bobClient.PostJsonAsync("/v1/authentication-test/posts", null, Token))
            .AssertForbidden();

        (await client.PostJsonAsync("/v1/authentication-test/posts", null, Token))
            .AssertUnauthorized();

        (await client.GetJsonAsync("/v1/authentication-test/guest-only", Token))
            .AssertOk()
            .AssertJson(new { guest = true });

        (await aliceClient.GetJsonAsync("/v1/authentication-test/guest-only", Token))
            .AssertForbidden();

        (await client.ActingAs("alice").GetJsonAsync("/v1/authentication-test/guest-only", Token))
            .AssertForbidden();

        (await client.WithHeader("X-Api-Key", "svc-secret").GetJsonAsync("/v1/authentication-test/api-key-only", Token))
            .AssertOk()
            .AssertJson(new { id = "service-account", auth_type = "api-key" });

        (await client.WithHeader("X-Api-Key", "wrong").GetJsonAsync("/v1/authentication-test/api-key-only", Token))
            .AssertUnauthorized();

        (await aliceClient.GetJsonAsync("/v1/authentication-test/multi-guard", Token))
            .AssertOk()
            .AssertJson(new { id = "alice", auth_type = "jwt" });

        (await client.WithHeader("X-Api-Key", "svc-secret").GetJsonAsync("/v1/authentication-test/multi-guard", Token))
            .AssertOk()
            .AssertJson(new { id = "service-account", auth_type = "api-key" });

        (await client.GetJsonAsync("/v1/authentication-test/multi-guard", Token))
            .AssertUnauthorized()
            .AssertHeader("WWW-Authenticate", "Bearer");

        (await aliceClient.PostJsonAsync("/v1/authentication-test/logout", null, Token))
            .AssertOk()
            .AssertJson(new { logged_out = true });

        (await aliceClient.GetJsonAsync("/v1/authentication-test/me", Token))
            .AssertUnauthorized();

        (await client.ActingAs("alice", roles: ["admin"]).GetJsonAsync("/v1/authentication-test/me", Token))
            .AssertOk()
            .AssertJson(new { id = "alice", is_admin = true, auth_type = "Test" });

        (await client.ActingAs("alice").PostJsonAsync("/v1/authentication-test/posts", null, Token))
            .AssertOk()
            .AssertJson(new { actor = "alice", allowed = true });
    }

    [Fact]
    public async Task AuthAndGuestAttributesWorkWithoutAmbientMiddleware()
    {
        var sink = new RecordingReportSink([]);
        await using var app = CreateApp(sink, useMiddleware: false);
        var client = await app.StartTestClientAsync(Token);

        var aliceTokens = await IssueForAsync(app, new AuthUser("alice"));
        var aliceClient = client.WithBearerToken(aliceTokens.AccessToken);

        (await aliceClient.GetJsonAsync("/v1/authentication-test/me", Token))
            .AssertOk()
            .AssertJsonPath("id", "alice");

        (await aliceClient.GetJsonAsync("/v1/authentication-test/gate-ctor", Token))
            .AssertOk()
            .AssertJson(new { actor = "alice", allowed = true });

        var bobTokens = await IssueForAsync(app, new AuthUser("bob"));
        (await client.WithBearerToken(bobTokens.AccessToken).GetJsonAsync("/v1/authentication-test/gate-ctor", Token))
            .AssertOk()
            .AssertJson(new { actor = "bob", allowed = false });

        (await aliceClient.GetJsonAsync("/v1/authentication-test/guest-only", Token))
            .AssertForbidden();

        (await client.GetJsonAsync("/v1/authentication-test/guest-only", Token))
            .AssertOk();

        (await client.WithBearerToken("not-a-jwt").GetJsonAsync("/v1/authentication-test/me", Token))
            .AssertUnauthorized()
            .AssertJsonPath("message", "Unauthenticated.");

        (await client.WithBearerToken("not-a-jwt").GetJsonAsync("/v1/authentication-test/multi-guard", Token))
            .AssertUnauthorized()
            .AssertJsonPath("message", "Unauthenticated.");

        var explicitGuardSink = new RecordingReportSink([]);
        await using var explicitGuardApp = CreateApp(explicitGuardSink, useMiddleware: true, middlewareGuard: "jwt");
        var explicitClient = await explicitGuardApp.StartTestClientAsync(Token);
        var explicitTokens = await IssueForAsync(explicitGuardApp, new AuthUser("alice"));
        (await explicitClient.WithBearerToken(explicitTokens.AccessToken).GetJsonAsync("/v1/authentication-test/me", Token))
            .AssertOk()
            .AssertJsonPath("id", "alice");
    }

    private static async Task<AuthTokenResult> IssueForAsync(WebApplication app, AuthUser user)
    {
        using var scope = app.Services.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<IAuthManager>();
        return await auth.IssueAsync(user, guardName: "jwt", cancellationToken: Token).ConfigureAwait(false);
    }

    private static WebApplication CreateApp(IExceptionReportSink sink, bool useMiddleware = true, string? middlewareGuard = null, ICacheDriver? cache = null) =>
        TestApi.Create(new ApplicationBuilderOptions
        {
            Services = services =>
            {
                TestAuth.Configure(services);
                services.AddSingleton(sink);
                services.AddSingleton<ArrayCache>();
                services.AddSingleton(provider => new CacheStore(cache ?? provider.GetRequiredService<ArrayCache>(), "auth-e2e", () => DateTimeOffset.UtcNow));
                services.AddSingleton(new JwtOptions { SigningKey = JwtSigningKey.FromSymmetric(SigningSecret) });
                new AuthenticationServiceProvider().Register(services);
                new JwtAuthenticationServiceProvider().Register(services);
                services.AddGateAbility("edit-posts", (actor, _) => ValueTask.FromResult(
                    actor.Name == "alice" ? AuthorizationResponse.Allow() : AuthorizationResponse.Deny("Editors only.")));
                TestRoutes.Controllers(typeof(AuthenticationTestController))(services);
            },
            Middleware = app =>
            {
                var registry = app.ApplicationServices.GetRequiredService<AuthGuardRegistry>();
                registry.ViaRequest("api-key", (request, _, _) =>
                {
                    if (request.GetHeader("X-Api-Key") == "svc-secret")
                        return Task.FromResult<ClaimsPrincipal?>(PrincipalFactory.Create(new AuthUser("service-account"), "api-key"));
                    return Task.FromResult<ClaimsPrincipal?>(null);
                });

                TestAuth.Use(app);
                if (useMiddleware)
                    app.UseLarasharpAuthentication(middlewareGuard);
            },
        });

    private sealed class RecordingReportSink(List<Exception> recorded) : IExceptionReportSink
    {
        public Task ReportAsync(
            Exception exception,
            LogLevel level,
            IReadOnlyDictionary<string, object?> context,
            CancellationToken cancellationToken = default)
        {
            recorded.Add(exception);
            return Task.CompletedTask;
        }
    }
}
