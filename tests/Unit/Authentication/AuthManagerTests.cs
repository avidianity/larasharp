using System.Security.Claims;
using Larasharp.Framework.Authentication;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Authentication.Drivers;
using Larasharp.Framework.Authentication.Events;
using Larasharp.Framework.Authorization;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Authentication;

public sealed class AuthManagerTests
{
    [Fact]
    public async Task StartupHidesUnknownGuardNames()
    {
        var services = new ServiceCollection().AddSingleton(new SettingsStore(new Dictionary<string, string>
        {
            ["AUTH_GUARD"] = "canaryGuard",
        }));
        var auth = new AuthenticationServiceProvider();
        auth.Register(services);
        await using var provider = services.BuildServiceProvider();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => auth.BootAsync(provider, Token));
        Assert.DoesNotContain("canaryGuard", error.ToString(), StringComparison.Ordinal);
        Assert.Contains("AUTH_GUARD", error.Message, StringComparison.Ordinal);
    }

    private static readonly DateTimeOffset FixedNow = new(2031, 2, 2, 12, 0, 0, TimeSpan.Zero);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ManagesGuardsExtensionsViaRequestUserStateEventsAndTelemetry()
    {
        var events = new RecordingEventDispatcher();
        var fakeGuard = new FakeTokenGuard("fake");
        var services = new ServiceCollection()
            .AddSingleton("scoped-marker")
            .BuildServiceProvider();
        await using var sp = services.ConfigureAwait(false);

        var manager = new AuthManager("fake", [new NullAuthGuard(), fakeGuard], services: services, events: events);

        Assert.Equal("fake", manager.DefaultGuard);
        Assert.Same(fakeGuard, manager.Guard());
        Assert.Same(fakeGuard, manager.Guard("fake"));
        Assert.IsType<NullAuthGuard>(manager.Guard("null"));
        Assert.Throws<InvalidOperationException>(() => manager.Guard("missing"));

        Assert.Null(manager.User);
        Assert.False(manager.Check);
        Assert.True(manager.Guest);
        Assert.Null(manager.Id);

        using var probe = new TelemetryProbe(AuthenticationTelemetry.SourceName);

        var authed = await manager.AuthenticateAsync(
            new AuthRequest(headers: new Dictionary<string, string> { ["Authorization"] = "Bearer valid" }),
            cancellationToken: Token);
        Assert.True(authed.IsAuthenticated);
        Assert.True(manager.Check);
        Assert.False(manager.Guest);
        Assert.Equal("user-1", manager.Id);
        Assert.Contains(events.Dispatched, e => e is Authenticated { Guard: "fake" });

        var failedAuth = await manager.AuthenticateAsync(
            new AuthRequest(headers: new Dictionary<string, string> { ["Authorization"] = "Bearer bad" }),
            cancellationToken: Token);
        Assert.False(failedAuth.IsAuthenticated);
        Assert.Equal("bad_token", failedAuth.FailureReason);
        Assert.Contains(events.Dispatched, e => e is Failed { Guard: "fake", Reason: "bad_token" });

        var loginToken = await manager.AttemptAsync(
            new Dictionary<string, string> { ["email"] = "alice@example.com", ["password"] = "secret" },
            cancellationToken: Token);
        Assert.NotNull(loginToken);
        Assert.Contains(events.Dispatched, e => e is Login { Guard: "fake", Identifier: "alice@example.com" });

        var badLogin = await manager.AttemptAsync(
            new Dictionary<string, string> { ["email"] = "alice@example.com", ["password"] = "wrong" },
            cancellationToken: Token);
        Assert.Null(badLogin);
        Assert.Contains(events.Dispatched, e => e is Failed { Guard: "fake", Identifier: "alice@example.com", Reason: "invalid_credentials" });

        var noIdLogin = await manager.AttemptAsync(
            new Dictionary<string, string> { ["password"] = "secret", ["other"] = "x" },
            cancellationToken: Token);
        Assert.NotNull(noIdLogin);
        Assert.Equal(FixedNow.AddHours(1), noIdLogin.ExpiresAt);
        Assert.Contains(events.Dispatched, e => e is Login { Guard: "fake", Identifier: "tok-login" });

        var issued = await manager.IssueAsync(new AuthUser("user-2"), cancellationToken: Token);
        Assert.Equal("tok-user-2", issued.TokenId);
        Assert.Contains(events.Dispatched, e => e is Login { Guard: "fake", Identifier: "user-2" });

        var refreshed = await manager.RefreshAsync("good-refresh", cancellationToken: Token);
        Assert.NotNull(refreshed);
        Assert.Contains(events.Dispatched, e => e is TokenRefreshed { Guard: "fake", TokenId: "refreshed-1" });

        var badRefresh = await manager.RefreshAsync("bad-refresh", cancellationToken: Token);
        Assert.Null(badRefresh);
        Assert.Contains(events.Dispatched, e => e is Failed { Guard: "fake", Reason: "invalid_refresh_token" });

        await manager.RevokeAsync("jti-123", cancellationToken: Token);
        Assert.Contains(events.Dispatched, e => e is Logout { Guard: "fake", TokenId: "jti-123" });
        Assert.Contains(events.Dispatched, e => e is TokenRevoked { Guard: "fake", TokenId: "jti-123" });

        await manager.RevokeAsync("header.payload.signature", cancellationToken: Token);
        Assert.Contains(events.Dispatched, e => e is Logout { Guard: "fake", TokenId: null });
        Assert.Contains(events.Dispatched, e => e is TokenRevoked { Guard: "fake", TokenId: "token" });

        manager.Extend("alt", new FakeTokenGuard("alt"));
        Assert.Equal("alt", manager.Guard("alt").Name);

        manager.ViaRequest("api-key", (req, provider, _) =>
        {
            var marker = provider.GetRequiredService<string>();
            if (req.GetHeader("X-Api-Key") == marker)
                return Task.FromResult<ClaimsPrincipal?>(PrincipalFactory.Create(new AuthUser("svc-1"), "api-key"));
            return Task.FromResult<ClaimsPrincipal?>(null);
        });

        var apiOk = await manager.AuthenticateAsync(
            new AuthRequest(headers: new Dictionary<string, string> { ["X-Api-Key"] = "scoped-marker" }),
            "api-key",
            Token);
        Assert.True(apiOk.IsAuthenticated);
        Assert.Equal("svc-1", manager.Id);

        var apiMiss = await manager.AuthenticateAsync(new AuthRequest(), "api-key", Token);
        Assert.False(apiMiss.IsAuthenticated);

        var reqGuard = manager.Guard("api-key");
        await Assert.ThrowsAsync<NotSupportedException>(() => reqGuard.AttemptAsync(new Dictionary<string, string>(), Token));
        await Assert.ThrowsAsync<NotSupportedException>(() => reqGuard.IssueAsync(new AuthUser("1"), null, Token));
        await Assert.ThrowsAsync<NotSupportedException>(() => reqGuard.RefreshAsync("r", Token));
        await Assert.ThrowsAsync<NotSupportedException>(() => reqGuard.RevokeAsync("id", Token));

        manager.SetUser(new ClaimsPrincipal(new ClaimsIdentity()));
        Assert.False(manager.Check);
        manager.SetUser(null);
        Assert.True(manager.Guest);

        var standalone = new AuthManager("null", [new NullAuthGuard()]);
        standalone.ViaRequest("probe", (_, provider, _) =>
        {
            Assert.Null(provider.GetService(typeof(string)));
            return Task.FromResult<ClaimsPrincipal?>(new ClaimsPrincipal(new ClaimsIdentity()));
        });
        Assert.False((await standalone.AuthenticateAsync(new AuthRequest(), "probe", Token)).IsAuthenticated);

        Assert.Contains(probe.Activities, a => a.OperationName == "auth.authenticate");
        Assert.Contains(probe.Counters, m => m.Name == "auth.attempts");
        Assert.Contains(probe.Counters, m => m.Name == "auth.failures");
        Assert.Contains(probe.Counters, m => m.Name == "auth.tokens.issued");
        Assert.Contains(probe.Counters, m => m.Name == "auth.tokens.revoked");
    }

    [Fact]
    public async Task NullGuardAndFallbackDefaultBehaveCleanly()
    {
        var nullGuard = new NullAuthGuard();
        Assert.Equal("null", nullGuard.Name);
        Assert.False((await nullGuard.AuthenticateAsync(new AuthRequest(), Token)).IsAuthenticated);
        Assert.Null(await nullGuard.AttemptAsync(new Dictionary<string, string>(), Token));
        await Assert.ThrowsAsync<NotSupportedException>(() => nullGuard.IssueAsync(new AuthUser("1"), null, Token));
        Assert.Null(await nullGuard.RefreshAsync("tok", Token));
        await nullGuard.RevokeAsync("tok", Token);

        var unregisteredManager = new AuthManager("unregistered", [nullGuard]);
        Assert.Throws<InvalidOperationException>(() => unregisteredManager.Guard());
        Assert.Throws<InvalidOperationException>(() => unregisteredManager.Guard("unregistered"));

        var explicitNullManager = new AuthManager("null", [nullGuard]);
        Assert.Same(nullGuard, explicitNullManager.Guard());

        var noFallbackManager = new AuthManager("missing", []);
        Assert.Throws<InvalidOperationException>(() => noFallbackManager.Guard());
    }

    [Fact]
    public async Task ServiceProviderWiresRevocationStoreDefaultGuardAndAccessActorBridge()
    {
        await RunWithProviderAsync(_ => { }, (_, scopeProvider) =>
        {
            Assert.IsType<NullTokenRevocationStore>(scopeProvider.GetRequiredService<ITokenRevocationStore>());
            Assert.Equal("null", scopeProvider.GetRequiredService<IAuthManager>().DefaultGuard);
            Assert.Same(GuestActor.Instance, scopeProvider.GetRequiredService<AccessActor>());
        });

        using var arrayCache = new ArrayCache();
        await RunWithProviderAsync(services =>
        {
            services.AddScoped(_ => new CacheStore(arrayCache, "auth-test", () => FixedNow));
            services.AddScoped<IAuthGuard>(_ => new FakeTokenGuard("custom"));
        }, (_, scopeProvider) =>
        {
            Assert.IsType<CacheTokenRevocationStore>(scopeProvider.GetRequiredService<ITokenRevocationStore>());
            var auth = scopeProvider.GetRequiredService<IAuthManager>();
            Assert.Equal("custom", auth.DefaultGuard);
            Assert.Same(GuestActor.Instance, scopeProvider.GetRequiredService<AccessActor>());
            auth.SetUser(PrincipalFactory.Create(new AuthUser("actor-42")));
            var actor = scopeProvider.GetRequiredService<AccessActor>();
            Assert.False(actor.IsGuest);
            Assert.Equal("actor-42", actor.Name);
        });

        using var fixture = new Fixture();
        await RunWithProviderAsync(
            services => services.AddSingleton(SettingsStore.Load(fixture.PathName)),
            (_, scopeProvider) => Assert.Equal("null", scopeProvider.GetRequiredService<IAuthManager>().DefaultGuard));
        await RunWithProviderAsync(services =>
        {
            services.AddSingleton(new AuthOptions("explicit"));
            services.AddSingleton<IAuthGuard>(new FakeTokenGuard("explicit"));
        }, (_, scopeProvider) => Assert.Equal("explicit", scopeProvider.GetRequiredService<IAuthManager>().DefaultGuard));
    }

    [Fact]
    public async Task BootValidatesDefaultGuardAndStrictScopeBuildPassesWithCacheAndJwtProviders()
    {
        using var fixture = new Fixture();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRouting();
        services.AddSingleton(SettingsStore.Load(fixture.PathName));
        new Larasharp.Framework.Foundation.FoundationServiceProvider().Register(services);
        new CacheServiceProvider().Register(services);
        new AuthorizationServiceProvider().Register(services);
        new AuthenticationServiceProvider().Register(services);
        new JwtAuthenticationServiceProvider().Register(services);

        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true,
        });

        await new AuthenticationServiceProvider().BootAsync(provider, Token);
        using var scope = provider.CreateScope();
        Assert.IsType<CacheTokenRevocationStore>(scope.ServiceProvider.GetRequiredService<ITokenRevocationStore>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IAuthManager>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<Larasharp.Framework.Authorization.Contracts.IGate>());

        var invalidServices = new ServiceCollection();
        invalidServices.AddSingleton(new AuthOptions("nonexistent-guard"));
        var authProvider = new AuthenticationServiceProvider();
        authProvider.Register(invalidServices);
        await using var invalidProvider = invalidServices.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true,
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => authProvider.BootAsync(invalidProvider, Token));
    }

    [Fact]
    public async Task ServerCheckFlagsNullTokenRevocationStoreWhenJwtGuardIsActive()
    {
        var services = new ServiceCollection();
        services.AddSingleton(new AuthOptions(JwtAuthGuard.GuardName));
        services.AddSingleton(new JwtOptions
        {
            SigningKey = JwtSigningKey.FromSymmetric(new Larasharp.Framework.Support.Secret(new string('k', 32))),
        });
        new AuthenticationServiceProvider().Register(services);
        new JwtAuthenticationServiceProvider().Register(services);

        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var issues = new Larasharp.Framework.Foundation.ServerIssues();
        foreach (var check in provider.GetServices<Larasharp.Framework.Foundation.ServerCheck>())
            check(provider, issues);

        Assert.Contains(issues.Messages, message => message.Contains("ITokenRevocationStore", StringComparison.Ordinal));
    }

    private static async Task RunWithProviderAsync(
        Action<IServiceCollection> configure,
        Action<IServiceProvider, IServiceProvider> assert)
    {
        var services = new ServiceCollection();
        configure(services);
        new AuthenticationServiceProvider().Register(services);
        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await using var lifetime = provider.ConfigureAwait(false);
        using var scope = provider.CreateScope();
        assert(provider, scope.ServiceProvider);
    }

    private sealed class FakeTokenGuard(string name) : IAuthGuard
    {
        public string Name => name;

        public Task<AuthResult> AuthenticateAsync(AuthRequest request, CancellationToken cancellationToken = default)
        {
            var token = request.GetBearerToken();
            if (token == "valid")
                return Task.FromResult(AuthResult.Succeeded(Name, PrincipalFactory.Create(new AuthUser("user-1"), Name), tokenId: "tok-1"));
            if (token == "bad")
                return Task.FromResult(AuthResult.Failed(Name, "bad_token"));
            return Task.FromResult(AuthResult.Unauthenticated(Name));
        }

        public Task<AuthTokenResult?> AttemptAsync(IReadOnlyDictionary<string, string> credentials, CancellationToken cancellationToken = default)
        {
            if (credentials.TryGetValue("password", out var password) && password == "secret")
            {
                return Task.FromResult<AuthTokenResult?>(
                    new AuthTokenResult("access-1", "Bearer", FixedNow.AddHours(1), "tok-login"));
            }

            return Task.FromResult<AuthTokenResult?>(null);
        }

        public Task<AuthTokenResult> IssueAsync(
            IAuthenticatable user,
            IReadOnlyDictionary<string, object?>? claims = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new AuthTokenResult("issued-" + user.AuthIdentifier, "Bearer", FixedNow.AddHours(1), "tok-" + user.AuthIdentifier));

        public Task<AuthTokenResult?> RefreshAsync(string refreshToken, CancellationToken cancellationToken = default) =>
            Task.FromResult(refreshToken == "good-refresh"
                ? new AuthTokenResult("access-2", "Bearer", FixedNow.AddHours(1), "refreshed-1", "refresh-2")
                : null);

        public Task RevokeAsync(string tokenOrId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
