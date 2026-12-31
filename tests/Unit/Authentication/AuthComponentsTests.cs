using System.Security.Claims;
using Larasharp.Framework.Authentication;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Authentication.Drivers;
using Larasharp.Framework.Authentication.Http;
using Larasharp.Framework.Authorization;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Support;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Xunit;

namespace Larasharp.Tests.Unit.Authentication;

public sealed class AuthComponentsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task UnreachableRevocationCacheRefusesReadsAndWrites()
    {
        var failure = new StackExchange.Redis.RedisConnectionException(StackExchange.Redis.ConnectionFailureType.UnableToConnect, StackExchange.Redis.CommandFlags.None, "private", null, StackExchange.Redis.CommandStatus.Unknown);
        var driver = new RedisCache(() => throw failure);
        var store = new CacheTokenRevocationStore(new CacheStore(driver, "auth", new Clock().Now));
        var ttl = TimeSpan.FromMinutes(1);
        foreach (var operation in new Func<Task>[]
        {
            () => store.IsRevokedAsync("token", Token),
            () => store.TryRevokeAsync("token", ttl, Token),
            () => store.RevokeAsync("token", ttl, Token),
        })
        {
            var error = await Assert.ThrowsAsync<HttpException>(operation);
            Assert.Equal(503, error.Status);
            Assert.Same(failure, error.InnerException);
            Assert.Equal("The request cache is temporarily unavailable. Try again shortly.", error.UserMessage);
        }
    }

    [Fact]
    public async Task CancellationDuringARevocationIsNotAnOutage()
    {
        CancellationTokenSource? request = null;
        var driver = new RedisCache(() =>
        {
            request!.Cancel();
            throw new TimeoutException("private");
        });
        var store = new CacheTokenRevocationStore(new CacheStore(driver, "auth", new Clock().Now));
        var ttl = TimeSpan.FromMinutes(1);
        foreach (var operation in new Func<CancellationToken, Task>[]
        {
            token => store.IsRevokedAsync("token", token),
            token => store.TryRevokeAsync("token", ttl, token),
            token => store.RevokeAsync("token", ttl, token),
        })
        {
            using var source = new CancellationTokenSource();
            request = source;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation(source.Token));
        }
    }

    [Fact]
    public void AuthRequestParsesBearerHeadersCookiesQueryAndHttpContext()
    {
        var req = new AuthRequest(
            headers: new Dictionary<string, string> { ["authorization"] = "bearer  abc.def.ghi  ", ["X-Api-Key"] = "k-1" },
            cookies: new Dictionary<string, string> { ["session"] = "s-1" },
            query: new Dictionary<string, string> { ["page"] = "2" },
            path: "/v1/me",
            method: "POST",
            scheme: "https");

        Assert.Equal("abc.def.ghi", req.GetBearerToken());
        Assert.Equal("k-1", req.GetHeader("x-api-key"));
        Assert.Null(req.GetHeader("X-Missing"));
        Assert.Equal("s-1", req.GetCookie("session"));
        Assert.Null(req.GetCookie("missing"));
        Assert.Equal("2", req.Query["PAGE"]);
        Assert.Equal("/v1/me", req.Path);
        Assert.Equal("POST", req.Method);
        Assert.Equal("https", req.Scheme);

        Assert.Null(new AuthRequest().GetBearerToken());
        Assert.Null(new AuthRequest(headers: new Dictionary<string, string> { ["Authorization"] = "Basic dXNlcjpwYXNz" }).GetBearerToken());
        Assert.Null(new AuthRequest(headers: new Dictionary<string, string> { ["Authorization"] = "Bearer   " }).GetBearerToken());

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Method = "GET";
        httpContext.Request.Scheme = "http";
        httpContext.Request.Path = "/v1/items";
        httpContext.Request.Headers["Authorization"] = "Bearer from-http";
        httpContext.Request.Headers["Cookie"] = "jwt_cookie=cookie-token";
        httpContext.Request.QueryString = new QueryString("?filter=active");

        var snapshot = AuthRequest.FromHttpContext(httpContext);
        Assert.Equal("from-http", snapshot.GetBearerToken());
        Assert.Equal("cookie-token", snapshot.GetCookie("jwt_cookie"));
        Assert.Equal("active", snapshot.Query["filter"]);
        Assert.Equal("/v1/items", snapshot.Path);
        Assert.Equal("GET", snapshot.Method);
        var emptyHttp = AuthRequest.FromHttpContext(new DefaultHttpContext());
        Assert.Equal("/", emptyHttp.Path);
        Assert.Equal("GET", emptyHttp.Method);
        Assert.Equal("http", emptyHttp.Scheme);
    }

    [Fact]
    public void AuthResultPrincipalFactoryAndAuthenticationExceptionWorkAsExpected()
    {
        IAuthenticatable minimal = new MinimalUser("u-9");
        Assert.Null(minimal.AuthPassword);
        Assert.Null(minimal.AuthClaims);

        var user = new AuthUser("u-1", "hashed", new Dictionary<string, string>
        {
            ["email"] = "alice@example.com",
            ["sub"] = "ignored-duplicate",
            [ClaimTypes.NameIdentifier] = "ignored-duplicate",
            [" "] = "ignored-blank",
        });

        var principal = PrincipalFactory.Create(user, "custom");
        Assert.Equal("u-1", PrincipalFactory.ExtractIdentifier(principal));
        Assert.Equal("alice@example.com", principal.FindFirstValue("email"));
        Assert.Single(principal.FindAll("sub"));

        var subOnly = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "sub-7")], "jwt"));
        Assert.Equal("sub-7", PrincipalFactory.ExtractIdentifier(subOnly));

        var nameOnly = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "name-8")], "jwt"));
        Assert.Equal("name-8", PrincipalFactory.ExtractIdentifier(nameOnly));

        var blankId = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, " ")], "jwt"));
        Assert.Null(PrincipalFactory.ExtractIdentifier(blankId));
        Assert.Same(GuestActor.Instance, PrincipalFactory.ToAccessActor(blankId));

        var emptyPrincipal = new ClaimsPrincipal();
        Assert.Null(PrincipalFactory.ExtractIdentifier(emptyPrincipal));
        Assert.Same(GuestActor.Instance, PrincipalFactory.ToAccessActor(emptyPrincipal));

        var unauthenticated = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "nope")]));
        Assert.Null(PrincipalFactory.ExtractIdentifier(unauthenticated));
        Assert.Same(GuestActor.Instance, PrincipalFactory.ToAccessActor(unauthenticated));
        Assert.Same(GuestActor.Instance, PrincipalFactory.ToAccessActor(null));

        var actor = PrincipalFactory.ToAccessActor(principal);
        Assert.IsType<Actor>(actor);
        Assert.Equal("u-1", actor.Name);
        Assert.False(GuestActor.Instance.IsInRole("admin"));
        Assert.Null(GuestActor.Instance.FindClaim("email"));
        Assert.Empty(GuestActor.Instance.Roles);
        Assert.Empty(GuestActor.Instance.Claims);

        var adminPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, "u-admin"),
            new Claim(ClaimTypes.Role, "admin"),
            new Claim("role", "auditor"),
            new Claim("email", "admin@example.test"),
        ], "jwt"));
        var adminActor = PrincipalFactory.ToAccessActor(adminPrincipal);
        Assert.Equal("u-admin", adminActor.Name);
        Assert.True(adminActor.IsInRole("admin"));
        Assert.True(adminActor.IsInRole("auditor"));
        Assert.False(adminActor.IsInRole("guest"));
        Assert.Equal("admin@example.test", adminActor.FindClaim("email"));
        Assert.Null(adminActor.FindClaim("missing"));

        var succeeded = AuthResult.Succeeded("jwt", principal, user, "jti-1");
        Assert.True(succeeded.IsAuthenticated);
        Assert.Same(principal, succeeded.Principal);
        Assert.Same(user, succeeded.User);
        Assert.Equal("jti-1", succeeded.TokenId);
        Assert.Equal("jwt", succeeded.Guard);
        Assert.Null(succeeded.FailureReason);

        var unauth = AuthResult.Unauthenticated("jwt");
        Assert.False(unauth.IsAuthenticated);
        Assert.Null(unauth.FailureReason);

        var failed = AuthResult.Failed("jwt", "expired");
        Assert.False(failed.IsAuthenticated);
        Assert.Equal("expired", failed.FailureReason);

        Assert.True(typeof(AuthenticationException).IsDefined(typeof(DontReportAttribute), inherit: false));
        var defaultEx = new AuthenticationException();
        Assert.Equal(StatusCodes.Status401Unauthorized, defaultEx.StatusCode);
        Assert.Equal("Bearer", defaultEx.Scheme);
        Assert.Equal("Bearer", defaultEx.Headers!["WWW-Authenticate"]);

        var customEx = new AuthenticationException("Token expired.", "ApiKey", "api-key");
        Assert.Equal("Token expired.", customEx.Message);
        Assert.Equal("ApiKey", customEx.Scheme);
        Assert.Equal("api-key", customEx.Guard);
        Assert.Equal("ApiKey", customEx.Headers!["WWW-Authenticate"]);

        var messageOnlyEx = new AuthenticationException("Custom message");
        Assert.Equal("Custom message", messageOnlyEx.Message);
        Assert.Equal("Bearer", messageOnlyEx.Scheme);

        var blankEx = new AuthenticationException(" ", " ", " ");
        Assert.Equal("Unauthenticated.", blankEx.Message);
        Assert.Equal("Bearer", blankEx.Scheme);
        Assert.Null(blankEx.Guard);

        var wrappedBlankEx = new AuthenticationException(" ", new InvalidOperationException("inner"));
        Assert.Equal("Unauthenticated.", wrappedBlankEx.Message);

        var wrappedEx = new AuthenticationException("Bad auth", new InvalidOperationException("inner"));
        Assert.Equal("Bad auth", wrappedEx.Message);
        Assert.IsType<InvalidOperationException>(wrappedEx.InnerException);
    }

    [Fact]
    public async Task InMemoryUserProviderAndRevocationStoresWorkWithFrozenClock()
    {
        var provider = new InMemoryUserProvider()
            .Add(new AuthUser("alice@example.com", "pw1", new Dictionary<string, string> { ["Tenant"] = "acme" }))
            .Add(new AuthUser("u-2", "pw2", new Dictionary<string, string> { ["email"] = "bob@example.com" }))
            .Add(new AuthUser("noclaims@example.com", "pw3"));

        Assert.Equal("noclaims@example.com", (await provider.FindByCredentialsAsync(new Dictionary<string, string> { ["email"] = "noclaims@example.com" }, Token))?.AuthIdentifier);

        Assert.Equal("u-2", (await provider.FindByIdAsync("u-2", Token))?.AuthIdentifier);
        Assert.Null(await provider.FindByIdAsync("missing", Token));

        Assert.Equal("u-2", (await provider.FindByCredentialsAsync(new Dictionary<string, string> { ["id"] = "u-2" }, Token))?.AuthIdentifier);
        Assert.Null(await provider.FindByCredentialsAsync(new Dictionary<string, string> { ["sub"] = "wrong-id" }, Token));
        Assert.Equal("u-2", (await provider.FindByCredentialsAsync(new Dictionary<string, string> { ["identifier"] = "u-2" }, Token))?.AuthIdentifier);
        Assert.Equal("alice@example.com", (await provider.FindByCredentialsAsync(new Dictionary<string, string> { ["username"] = "alice@example.com" }, Token))?.AuthIdentifier);
        Assert.Null(await provider.FindByCredentialsAsync(new Dictionary<string, string> { ["email"] = "wrong@example.com", ["tenant"] = "acme" }, Token));
        Assert.Equal("u-2", (await provider.FindByCredentialsAsync(new Dictionary<string, string> { ["email"] = "BOB@EXAMPLE.COM", ["password"] = "x" }, Token))?.AuthIdentifier);
        Assert.Equal("alice@example.com", (await provider.FindByCredentialsAsync(new Dictionary<string, string> { ["email"] = "ALICE@EXAMPLE.COM", ["tenant"] = "ACME" }, Token))?.AuthIdentifier);
        Assert.Null(await provider.FindByCredentialsAsync(new Dictionary<string, string> { ["password"] = "only-password" }, Token));
        Assert.Null(await provider.FindByCredentialsAsync(new Dictionary<string, string> { ["email"] = "nobody@example.com" }, Token));
        Assert.Null(await provider.FindByCredentialsAsync(new Dictionary<string, string> { ["tenant"] = "wrong" }, Token));

        var nullStore = new NullTokenRevocationStore();
        await nullStore.RevokeAsync("tok-1", TimeSpan.FromMinutes(5), Token);
        Assert.False(await nullStore.TryRevokeAsync("tok-1", TimeSpan.FromMinutes(5), Token));
        Assert.False(await nullStore.IsRevokedAsync("tok-1", Token));

        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2030, 6, 1, 12, 0, 0, TimeSpan.Zero));
        using var arrayCache = new ArrayCache(clock);
        var cache = new CacheStore(arrayCache, "revocation", clock.Now);
        var store = new CacheTokenRevocationStore(cache);

        Assert.False(await store.IsRevokedAsync("tok-a", Token));
        await store.RevokeAsync("tok-zero", TimeSpan.Zero, Token);
        Assert.False(await store.IsRevokedAsync("tok-zero", Token));
        Assert.False(await store.TryRevokeAsync("tok-zero", TimeSpan.Zero, Token));

        Assert.True(await store.TryRevokeAsync("tok-atomic", TimeSpan.FromTicks(1), Token));
        Assert.False(await store.TryRevokeAsync("tok-atomic", TimeSpan.FromMinutes(1), Token));
        Assert.True(await store.IsRevokedAsync("tok-atomic", Token));

        await store.RevokeAsync("tok-a", TimeSpan.FromMinutes(5), Token);
        Assert.True(await store.IsRevokedAsync("tok-a", Token));
        Assert.False(await store.TryRevokeAsync("tok-a", TimeSpan.FromMinutes(5), Token));

        clock.Advance(TimeSpan.FromMinutes(6));
        Assert.False(await store.IsRevokedAsync("tok-a", Token));
        Assert.True(await store.TryRevokeAsync("tok-a", TimeSpan.FromMinutes(5), Token));
    }

    [Fact]
    public async Task AuthAndGuestFiltersHandlePrePopulatedManagerAndEmptyPrincipals()
    {
        var manager = new AuthManager("null", [new NullAuthGuard()]);
        manager.SetUser(new ClaimsPrincipal());
        Assert.False(manager.Check);

        var services = new ServiceCollection().AddSingleton<IAuthManager>(manager).BuildServiceProvider();
        await using var sp = services.ConfigureAwait(false);

        var reqGuard = new RequestAuthGuard("req", (_, _, _) => Task.FromResult<ClaimsPrincipal?>(new ClaimsPrincipal()), services);
        Assert.False((await reqGuard.AuthenticateAsync(new AuthRequest(), Token)).IsAuthenticated);

        var principal = PrincipalFactory.Create(new AuthUser("preloaded"), "custom");
        manager.SetUser(principal);

        var authHttp = new DefaultHttpContext { RequestServices = services, User = new ClaimsPrincipal() };
        var authContext = CreateActionContext(authHttp);
        var nextCalled = false;
        await new AuthAttribute().OnActionExecutionAsync(authContext, () =>
        {
            nextCalled = true;
            return Task.FromResult(CreateExecutedContext(authContext));
        });
        Assert.True(nextCalled);
        Assert.Same(principal, authHttp.User);

        var guestHttp = new DefaultHttpContext { RequestServices = services, User = new ClaimsPrincipal() };
        var guestContext = CreateActionContext(guestHttp);
        await Assert.ThrowsAsync<HttpException>(() =>
            new GuestAttribute().OnActionExecutionAsync(guestContext, () => Task.FromResult(CreateExecutedContext(guestContext))));

        var emptyServices = new ServiceCollection().BuildServiceProvider();
        await using var emptySp = emptyServices.ConfigureAwait(false);
        var guestNoAuthHttp = new DefaultHttpContext { RequestServices = emptyServices, User = new ClaimsPrincipal() };
        var guestNoAuthCtx = CreateActionContext(guestNoAuthHttp);
        var guestAllowed = false;
        await new GuestAttribute().OnActionExecutionAsync(guestNoAuthCtx, () =>
        {
            guestAllowed = true;
            return Task.FromResult(CreateExecutedContext(guestNoAuthCtx));
        });
        Assert.True(guestAllowed);

        var dispatched = new RecordingEventDispatcher();
        var failingGuard = new RequestAuthGuard("probe", (req, _, _) =>
            Task.FromResult(req.GetBearerToken() == "ok"
                ? PrincipalFactory.Create(new AuthUser("probe-user"), "probe")
                : null), services);
        var probeManager = new AuthManager("probe", [new NullAuthGuard(), failingGuard], events: dispatched);
        var probeServices = new ServiceCollection().AddSingleton<IAuthManager>(probeManager).BuildServiceProvider();
        await using var probeSp = probeServices.ConfigureAwait(false);

        var guestBadTokenHttp = new DefaultHttpContext { RequestServices = probeServices };
        guestBadTokenHttp.Request.Headers.Authorization = "Bearer wrong";
        var guestBadCtx = CreateActionContext(guestBadTokenHttp);
        var passed = false;
        await new GuestAttribute().OnActionExecutionAsync(guestBadCtx, () =>
        {
            passed = true;
            return Task.FromResult(CreateExecutedContext(guestBadCtx));
        });
        Assert.True(passed);
        Assert.Empty(dispatched.Dispatched);
        Assert.Null(probeManager.User);

        var guestValidTokenHttp = new DefaultHttpContext { RequestServices = probeServices };
        guestValidTokenHttp.Request.Headers.Authorization = "Bearer ok";
        var guestValidCtx = CreateActionContext(guestValidTokenHttp);
        await Assert.ThrowsAsync<HttpException>(() =>
            new GuestAttribute("probe").OnActionExecutionAsync(guestValidCtx, () => Task.FromResult(CreateExecutedContext(guestValidCtx))));
        Assert.Null(probeManager.User);
        Assert.Empty(dispatched.Dispatched);

        var otherGuardCtx = CreateActionContext(guestValidTokenHttp);
        var otherGuardPassed = false;
        await new GuestAttribute("null").OnActionExecutionAsync(otherGuardCtx, () =>
        {
            otherGuardPassed = true;
            return Task.FromResult(CreateExecutedContext(otherGuardCtx));
        });
        Assert.True(otherGuardPassed);
    }

    private static ActionExecutingContext CreateActionContext(HttpContext httpContext) =>
        new(new ActionContext(httpContext, new RouteData(), new ActionDescriptor()), [], new Dictionary<string, object?>(), new object());

    private static ActionExecutedContext CreateExecutedContext(ActionExecutingContext executing) =>
        new(executing, [], executing.Controller);

    private sealed class MinimalUser(string id) : IAuthenticatable
    {
        public string AuthIdentifier => id;
    }
}
