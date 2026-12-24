using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Http.RateLimiting;
using Larasharp.Tests.Support.Http;
using System.Net;
using System.Security.Claims;
using Xunit;

namespace Larasharp.Tests.Feature.Http;

public sealed class RateLimitTests
{
    [Fact]
    public void TheStartingLimitsMatchTheDesign()
    {
        var limits = new HttpOptions().RateLimits;
        Assert.Equal(300, limits["api"]);
        Assert.Equal(10, limits["sign-in"]);
        Assert.Equal(30, limits["uploads"]);
    }

    [Fact]
    public async Task EveryRouteCountsAgainstApiByDefault()
    {
        await using var app = TestApi.Create(Widgets.Setup(options => options.RateLimits["api"] = 3));
        using var api = await app.StartClientAsync();
        var remaining = new List<string>();
        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var response = await api.GetPathAsync("/health");
            remaining.Add(response.Headers.GetValues(RequestLimiter.RemainingHeader).Single());
            Assert.Equal("3", response.Headers.GetValues(RequestLimiter.LimitHeader).Single());
        }

        var clock = app.Service<TimeProvider>();
        var before = clock.GetUtcNow().ToUnixTimeSeconds();
        using var refused = await api.GetPathAsync("/v1/test-widgets");
        var body = await TestApi.ReadAsync(refused);
        Assert.Equal(["2", "1", "0"], remaining);
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal("too_many_requests", body["code"]?.GetValue<string>());
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        var delay = int.Parse(refused.Headers.GetValues("Retry-After").Single(), culture);
        Assert.InRange(delay, 1, 60);
        var reset = long.Parse(refused.Headers.GetValues("X-RateLimit-Reset").Single(), culture);
        Assert.InRange(reset, before + delay - 1, clock.GetUtcNow().ToUnixTimeSeconds() + delay);
        Assert.Equal("0", refused.Headers.GetValues(RequestLimiter.RemainingHeader).Single());
    }

    [Fact]
    public async Task ANamedLimiterCountsSeparately()
    {
        await using var app = TestApi.Create(Widgets.Setup(options => options.RateLimits["sign-in"] = 1));
        using var api = await app.StartClientAsync();
        using var first = await api.SendJsonAsync(HttpMethod.Post, "/v1/test-sign-ins");
        using var second = await api.SendJsonAsync(HttpMethod.Post, "/v1/test-sign-ins");
        using var other = await api.GetPathAsync("/health");
        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.TooManyRequests), (first.StatusCode, second.StatusCode));
        Assert.Equal("1", second.Headers.GetValues(RequestLimiter.LimitHeader).Single());
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
    }

    [Fact]
    public async Task EachCallerHasItsOwnCount()
    {
        await using var app = TestApi.Create(Widgets.Setup(options =>
        {
            options.RateLimits["api"] = 1;
            options.Caller = context => context.Request.Headers["X-Test-User"].ToString();
        }));
        using var api = await app.StartClientAsync();
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(api, "alice"));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(api, "bob"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await StatusAsync(api, "alice"));
    }

    [Fact]
    public void TheDefaultCallerIsTheUserOrTheAddress()
    {
        var options = new HttpOptions();
        var anonymous = new DefaultHttpContext();
        anonymous.Connection.RemoteIpAddress = IPAddress.Loopback;
        var signedIn = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "42")], "test")) };
        Assert.Equal("anonymous:127.0.0.1", options.Caller(anonymous));
        Assert.Equal("user:42", options.Caller(signedIn));
    }

    [Fact]
    public async Task DistinctAuthorizationHeadersFromSameIpShareIpThrottleBucket()
    {
        await using var app = TestApi.Create(Widgets.Setup(options => options.RateLimits["api"] = 1));
        using var api = await app.StartClientAsync();

        Assert.Equal(HttpStatusCode.OK, await StatusWithAuthorizationAsync(api, "Bearer token-a"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await StatusWithAuthorizationAsync(api, "Bearer token-b"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await StatusWithAuthorizationAsync(api, "Bearer token-c"));
    }

    [Fact]
    public async Task CountsRestartWithTheProcess()
    {
        var setup = Widgets.Setup(options => options.RateLimits["api"] = 1);
        await using (var first = TestApi.Create(setup))
        {
            using var api = await first.StartClientAsync();
            using var allowed = await api.GetPathAsync("/health");
            using var refused = await api.GetPathAsync("/health");
            Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        }

        await using var second = TestApi.Create(setup);
        using var restarted = await second.StartClientAsync();
        using var response = await restarted.GetPathAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task RateLimitHeadersSurviveDownstreamHttpExceptions()
    {
        await using var app = TestApi.Create(Widgets.Setup(options => options.RateLimits["api"] = 5));
        using var api = await app.StartClientAsync();

        var expectedRemaining = 4;
        foreach (var status in new[] { 404, 422, 500 })
        {
            using var response = await api.GetPathAsync("/v1/test-failures/" + status);
            Assert.Equal(status, (int)response.StatusCode);
            Assert.Equal("5", response.Headers.GetValues(RequestLimiter.LimitHeader).Single());
            Assert.Equal(
                expectedRemaining.ToString(System.Globalization.CultureInfo.InvariantCulture),
                response.Headers.GetValues(RequestLimiter.RemainingHeader).Single());
            expectedRemaining--;
        }
    }

    [Fact]
    public async Task MissingDefaultApiLimiterFailsFastAtPreflight()
    {
        var setup = new Larasharp.Framework.Bootstrap.ApplicationBuilderOptions
        {
            Options = options => options.RateLimits.Remove(HttpOptions.DefaultLimiter),
            Services = TestRoutes.Controllers(),
        };
        await using var app = TestApi.Create(setup);
        await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartClientAsync());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task NonPositiveRateLimitFailsFastAtPreflight(int limit)
    {
        var setup = new Larasharp.Framework.Bootstrap.ApplicationBuilderOptions
        {
            Options = options => options.RateLimits[HttpOptions.DefaultLimiter] = limit,
            Services = TestRoutes.Controllers(),
        };
        await using var app = TestApi.Create(setup);
        await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartClientAsync());
    }

    [Fact]
    public async Task ExpiredLocalRateLimitPartitionsAreEvicted()
    {
        var clock = new ManualTime();
        await using var app = TestApi.Create(Widgets.Setup(
            options =>
            {
                options.RateLimits["api"] = 1;
                options.Caller = context => context.Request.Headers["X-Test-User"].ToString();
            },
            services => services.AddSingleton<TimeProvider>(clock)));
        using var api = await app.StartClientAsync();
        var throttle = app.Service<RequestLimiter>();

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(api, "alice"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await StatusAsync(api, "alice"));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(api, "bob"));
        Assert.Equal(2, throttle.TrackedCount);

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(api, "charlie"));
        Assert.Equal(1, throttle.TrackedCount);
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(api, "alice"));
    }

    [Fact]
    public async Task CustomThrottleStoreReplacesDefaultMemoryLimiter()
    {
        var clock = new ManualTime();
        var custom = new FixedThrottleStore(clock);
        await using var app = TestApi.Create(Widgets.Setup(
            options => options.RateLimits["api"] = 1,
            services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddSingleton<IThrottleStore>(custom);
            }));
        using var api = await app.StartClientAsync();
        Assert.Equal(0, app.Service<RequestLimiter>().TrackedCount);
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(api, "alice"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await StatusAsync(api, "alice"));
        Assert.Equal(2, custom.Calls);
    }

    private sealed class FixedThrottleStore(TimeProvider time) : IThrottleStore
    {
        public int Calls { get; private set; }

        public ValueTask<(long Count, DateTimeOffset ResetAt)> IncrementAsync(
            string limiter,
            string caller,
            TimeSpan window,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(((long)++Calls, time.GetUtcNow() + window));

        public ValueTask DecrementAsync(string limiter, string caller, CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;
    }

    private static async Task<HttpStatusCode> StatusAsync(HttpClient api, string user)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/health", UriKind.Relative));
        request.Headers.Add("X-Test-User", user);
        using var response = await api.SendAsync(request, TestApi.Cancellation).ConfigureAwait(false);
        return response.StatusCode;
    }

    private static async Task<HttpStatusCode> StatusWithAuthorizationAsync(HttpClient api, string authorization)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/health", UriKind.Relative));
        request.Headers.TryAddWithoutValidation("Authorization", authorization);
        using var response = await api.SendAsync(request, TestApi.Cancellation).ConfigureAwait(false);
        return response.StatusCode;
    }
}
