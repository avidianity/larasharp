using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Filesystem.Drivers;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Support;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Resolvers;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy;

/// <summary>Finds tenants through file links on a host that all tenants share, and checks which host new links get.</summary>
public sealed class TenantLinkTests
{
    private const string Files = "https://files.example.com/files/";
    private const string Shared = "TENANCY_SHARED_HOSTS=api.example.com,second.example.com";
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(5);
    private static readonly Tenant A = TenancyServices.NewTenant("aa") with { Hostname = "aa.example.com" };
    private static readonly Tenant B = TenancyServices.NewTenant("bb");

    [Theory]
    [InlineData(null)]
    [InlineData("other disk")]
    public Task SignedLinkNamesItsTenant(string? disk) => RunAsync(async (services, store) =>
    {
        var link = await LinkAsync(services, A, files => files.Disk(disk).TemporaryUrl("a.txt", Ttl)).ConfigureAwait(true);

        Assert.Equal(A.Id, (await ResolveAsync(services, link).ConfigureAwait(true))?.Id);
        Assert.Equal(A.Id, (await ResolveAsync(services, link, method: "HEAD").ConfigureAwait(true))?.Id);
        Assert.Equal(1, store.Calls);
    });

    /// <summary>The store counts every read, so a refused link reads nothing at all.</summary>
    [Fact]
    public Task ChangedOrExpiredLinkReadsNothing() => RunAsync(async (services, store) =>
    {
        var link = await LinkAsync(services, A, static files => files.Disk().TemporaryUrl("a.txt", Ttl)).ConfigureAwait(true);
        var other = await LinkAsync(services, A, static files => files.Disk("other disk").TemporaryUrl("a.txt", Ttl)).ConfigureAwait(true);
        var text = link.AbsoluteUri;
        string[] changed =
        [
            text.Replace(IsolationKey.Encode(A.Id.ToString("D")), IsolationKey.Encode(B.Id.ToString("D")), StringComparison.Ordinal),
            text.Replace("a.txt", "b.txt", StringComparison.Ordinal),
            text.Replace("expires=", "expires=9", StringComparison.Ordinal),
            text[..^1] + (text[^1] == '0' ? '1' : '0'),
            text[..text.IndexOf("&signature", StringComparison.Ordinal)],
            text + "&more=1",
            text.Replace("/files/", "/other/", StringComparison.Ordinal),
            text.Replace("/files/", "/files/~other%20disk/", StringComparison.Ordinal),
            other.AbsoluteUri.Replace("/~other%20disk/", "/", StringComparison.Ordinal),
        ];

        foreach (var address in changed)
        {
            Assert.NotEqual(text, address);
            Assert.Null(await ResolveAsync(services, new Uri(address)).ConfigureAwait(true));
        }
        Assert.Null(await ResolveAsync(services, link, method: "POST").ConfigureAwait(true));
        Assert.Null(await ResolveAsync(services, link, host: "aa.example.com").ConfigureAwait(true));
        services.GetRequiredService<Clock>().Freeze(DateTimeOffset.UtcNow + Ttl + Ttl);
        Assert.Null(await ResolveAsync(services, link).ConfigureAwait(true));
        Assert.Equal(0, store.Calls);
    });

    [Fact]
    public Task LinkWithoutASignatureNamesItsTenant() => RunAsync(static async (services, _) =>
    {
        var link = await LinkAsync(services, A, static files => files.Disk().Url("a.txt")).ConfigureAwait(true);

        Assert.Equal(A.Id, (await ResolveAsync(services, link).ConfigureAwait(true))?.Id);
    });

    [Theory]
    [InlineData("https://localhost/files/", null, "api.example.com", "api.example.com")]
    [InlineData("https://localhost/files/", "second.example.com", "second.example.com", "second.example.com")]
    [InlineData("https://localhost/files/", "other.example.com", "api.example.com", "api.example.com")]
    [InlineData("https://second.example.com/files/", null, "second.example.com", "second.example.com")]
    [InlineData("https://second.example.com/files/", "api.example.com", "second.example.com", "second.example.com")]
    [InlineData("https://cdn.example.net/files/", null, "api.example.com", "cdn.example.net")]
    public Task NewLinksUseASharedHost(string configured, string? requestHost, string signedHost, string publicHost) => RunAsync(
        async (services, _) =>
        {
            services.GetRequiredService<IHttpContextAccessor>().HttpContext = requestHost is null ? null : NewRequest(new Uri("https://" + requestHost));
            foreach (var tenant in (Tenant[])[A, B])
            {
                Assert.Equal(signedHost, (await LinkAsync(services, tenant, static files => files.Disk().TemporaryUrl("a.txt", Ttl)).ConfigureAwait(true)).Host);
                Assert.Equal(publicHost, (await LinkAsync(services, tenant, static files => files.Disk().Url("a.txt")).ConfigureAwait(true)).Host);
            }
        },
        configured);

    [Fact]
    public Task FileWithoutATenantKeepsTheConfiguredHost() => RunAsync(static (services, _) =>
        services.GetRequiredService<ITenancy>().RunCentralAsync(static central =>
        {
            Assert.Equal("files.example.com", central.GetRequiredService<FilesystemManager>().Disk().TemporaryUrl("a.txt", Ttl).Host);
            return Task.CompletedTask;
        }));

    private static Task RunAsync(Func<IServiceProvider, CountingTenantStore, Task> test, string configured = Files)
    {
        var store = new CountingTenantStore(static id => Task.FromResult<Tenant?>(id == A.Id.ToString("D") ? A : B));
        return TenantDisks.RunAsync(configured, Shared, store, new MemoryStorage(), services => test(services, store));
    }

    private static Task<Uri> LinkAsync(IServiceProvider services, Tenant tenant, Func<FilesystemManager, Uri> create) =>
        services.GetRequiredService<ITenancy>().RunAsync(tenant, scoped =>
        {
            var files = scoped.GetRequiredService<FilesystemManager>();
            return Task.FromResult(create(files));
        });

    private static async Task<Tenant?> ResolveAsync(IServiceProvider services, Uri link, string method = "GET", string host = "api.example.com")
    {
        var resolver = ActivatorUtilities.CreateInstance<LinkTenantResolver>(services);
        var request = NewRequest(link);
        request.Request.Method = method;
        request.Request.Host = new HostString(host);
        return await resolver.ResolveAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    private static DefaultHttpContext NewRequest(Uri address) => new()
    {
        Request =
        {
            Method = "GET",
            Host = new HostString(address.Host),
            Path = PathString.FromUriComponent(address),
            QueryString = QueryString.FromUriComponent(address),
        },
    };
}
