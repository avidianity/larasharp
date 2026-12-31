using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Resolvers;
using Larasharp.Tests.Support.Http;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy;

public sealed class TenantLookupTests
{
    private static readonly Tenant A = new(Guid.CreateVersion7(), "aa", "aa", "UTC", TenantStatus.Active, "tenant_aa");
    private readonly ManualTime time = new();
    private readonly CountingTenantStore store = new(static key => Task.FromResult(key == "aa.test" ? A : null));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("aa.test")]
    [InlineData("unknown.test")]
    public async Task RemembersKnownAndUnknownHostnamesUntilTheyExpire(string hostname)
    {
        var lookup = Lookup();
        var first = await lookup.ByHostnameAsync(hostname, Token);
        time.Advance(TimeSpan.FromSeconds(4.9));
        Assert.Same(first, await lookup.ByHostnameAsync(hostname, Token));
        Assert.Equal(1, store.Calls);

        time.Advance(TimeSpan.FromSeconds(0.2));
        await lookup.ByHostnameAsync(hostname, Token);
        Assert.Equal(2, store.Calls);
    }

    [Fact]
    public async Task RandomHostnamesNeitherGrowMemoryNorPushOutTenants()
    {
        var lookup = Lookup(capacity: 10);
        await lookup.ByHostnameAsync("aa.test", Token);
        for (var index = 0; index < 1_000; index++)
            await lookup.ByHostnameAsync(index.ToString(CultureInfo.InvariantCulture), Token);

        Assert.Equal(11, lookup.Count);
        await lookup.ByHostnameAsync("aa.test", Token);
        Assert.Equal(1_001, store.Calls);
    }

    [Fact]
    public async Task ConcurrentLookupsShareOneQueryThatOutlivesTheFirstCaller()
    {
        var answer = new TaskCompletionSource<Tenant?>(TaskCreationOptions.RunContinuationsAsynchronously);
        store.Find = _ => answer.Task;
        var lookup = Lookup();
        using var firstCaller = new CancellationTokenSource();
        var first = lookup.ByHostnameAsync("aa.test", firstCaller.Token);
        var others = Enumerable.Range(0, 50).Select(_ => lookup.ByHostnameAsync("aa.test", Token)).ToArray();

        await firstCaller.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        answer.SetResult(A);

        Assert.All(await Task.WhenAll(others), found => Assert.Same(A, found));
        Assert.Equal(1, store.Calls);
    }

    [Fact]
    public async Task FailureIsNotRemembered()
    {
        store.Find = static _ => Task.FromException<Tenant?>(new TimeoutException("database"));
        var lookup = Lookup();
        await Assert.ThrowsAsync<TimeoutException>(() => lookup.ByCodeAsync("aa", Token));

        store.Find = static _ => Task.FromResult<Tenant?>(A);
        Assert.Same(A, await lookup.ByCodeAsync("aa", Token));
        Assert.Same(A, await lookup.ByIdAsync(A.Id, Token));
        Assert.Equal(3, store.Calls);
    }

    [Fact]
    public async Task ZeroLifetimeAsksEveryTime()
    {
        var lookup = Lookup(lifetime: TimeSpan.Zero);
        await lookup.ByHostnameAsync("aa.test", Token);
        await lookup.ByHostnameAsync("aa.test", Token);
        Assert.Equal(2, store.Calls);
    }

    [Theory]
    [InlineData("admin.example.com")]
    [InlineData("api.example.com")]
    public async Task HostnameAndOriginResolversIgnoreReservedHostsEvenWhenPresentInStore(string reservedHost)
    {
        var reservedStore = new CountingTenantStore(key => Task.FromResult(
            key is "admin.example.com" or "api.example.com" or "aa.example.com" ? A : null));
        var options = new TenancyOptions
        {
            CentralHosts = ["admin.example.com"],
            SharedHosts = ["api.example.com"],
        }.Validated();
        var lookup = new TenantLookup(reservedStore, options, time);
        var hostnameResolver = new HostnameTenantResolver(lookup, options);
        var originResolver = new OriginTenantResolver(lookup, options);

        var hostContext = new DefaultHttpContext();
        hostContext.Request.Host = new HostString(reservedHost);
        Assert.Null(await hostnameResolver.ResolveAsync(hostContext, Token));
        Assert.Equal(0, reservedStore.Calls);

        var originContext = new DefaultHttpContext();
        originContext.Request.Host = new HostString("api.example.com");
        originContext.Request.Headers.Origin = $"https://{reservedHost}";
        Assert.Null(await originResolver.ResolveAsync(originContext, Token));
        Assert.Equal(0, reservedStore.Calls);

        var validHostContext = new DefaultHttpContext();
        validHostContext.Request.Host = new HostString("aa.example.com");
        Assert.Same(A, await hostnameResolver.ResolveAsync(validHostContext, Token));

        var validOriginContext = new DefaultHttpContext();
        validOriginContext.Request.Host = new HostString("api.example.com");
        validOriginContext.Request.Headers.Origin = "https://aa.example.com";
        Assert.Same(A, await originResolver.ResolveAsync(validOriginContext, Token));
    }

    private TenantLookup Lookup(int capacity = 100, TimeSpan? lifetime = null) =>
        new(store, new TenancyOptions { MaxCacheEntries = capacity, CacheLifetime = lifetime ?? TimeSpan.FromSeconds(5) }, time);
}
