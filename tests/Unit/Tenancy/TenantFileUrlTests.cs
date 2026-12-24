using Larasharp.Framework.Configuration;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Filesystem.Contracts;
using Larasharp.Framework.Filesystem.Drivers;
using Larasharp.Framework.Support;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Tests.Support.Core;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy;

/// <summary>Checks which host the file URLs of a tenant have, for every kind of FILESYSTEM_URL.</summary>
public sealed class TenantFileUrlTests
{
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(5);
    private static readonly Tenant A = TenancyServices.NewTenant("aa") with { Hostname = "aa.example.com" };
    private static readonly Tenant Nameless = TenancyServices.NewTenant("bb");

    [Theory]
    [InlineData("https://localhost/files/", "https://aa.example.com/files/")]
    [InlineData("https://admin.example.com:8443/private/files/", "https://aa.example.com:8443/private/files/")]
    [InlineData("https://app.example.com/files/", "https://aa.example.com/files/")]
    [InlineData("https://aa.example.com/files/", "https://aa.example.com/files/")]
    public Task FilesOfTheApplicationUseTheHostnameOfTheTenant(string configured, string expected) => RunAsync(configured, A, async disk =>
    {
        await PutAsync(disk).ConfigureAwait(true);
        foreach (var url in (Uri[])[disk.Url("a.txt"), disk.TemporaryUrl("a.txt", Ttl), disk.DirectTemporaryUrl("a.txt", Ttl)])
        {
            Assert.StartsWith(expected + "~iso/", url.AbsoluteUri, StringComparison.Ordinal);
            await AssertOpensAsync(disk, url).ConfigureAwait(true);
            await AssertOpensAsync(disk, new UriBuilder(url) { Host = "second.example.com" }.Uri).ConfigureAwait(true);
        }
    });

    [Fact]
    public Task UrlOfACdnStaysAndASignedUrlLeavesIt() => RunAsync("https://cdn.example.net/files/", A, static disk =>
    {
        Assert.Equal("cdn.example.net", disk.Url("a.txt").Host);
        Assert.Equal("aa.example.com", disk.TemporaryUrl("a.txt", Ttl).Host);
        return Task.CompletedTask;
    });

    [Fact]
    public Task DirectUrlOfAnExternalStoreStays() => RunAsync("https://localhost/files/", A, static disk =>
    {
        Assert.Equal("store.example.net", disk.DirectTemporaryUrl("a.txt", Ttl).Host);
        return Task.CompletedTask;
    }, new ExternalStore());

    [Fact]
    public Task TenantWithoutAHostnameGetsAClearError() => RunAsync("https://localhost/files/", Nameless, static async disk =>
    {
        foreach (var make in (Func<Uri>[])[() => disk.Url("a.txt"), () => disk.TemporaryUrl("a.txt", Ttl)])
            Assert.Equal(
                "Tenant 'bb' has no hostname for its file URLs. Run 'tenant:hostname bb --add=<hostname>'.",
                Assert.Throws<TenancyException>(make).Message);
        await PutAsync(disk).ConfigureAwait(true);
    });

    [Fact]
    public Task CentralFilesKeepTheConfiguredHost() => RunAsync("https://localhost/files/", null, static async disk =>
    {
        await PutAsync(disk).ConfigureAwait(true);
        var url = disk.TemporaryUrl("a.txt", Ttl);
        Assert.StartsWith("https://localhost/files/a.txt?", url.AbsoluteUri, StringComparison.Ordinal);
        await AssertOpensAsync(disk, url).ConfigureAwait(true);
        Assert.Null(await disk.OpenUrlAsync(new UriBuilder(url) { Host = "aa.example.com" }.Uri, TestContext.Current.CancellationToken).ConfigureAwait(true));
    });

    private static async Task RunAsync(string configured, Tenant? tenant, Func<StorageDisk, Task> test, IFilesystemDriver? driver = null)
    {
        using var fixture = new Fixture();
        var environment = await File.ReadAllTextAsync(fixture.PathName, TestContext.Current.CancellationToken).ConfigureAwait(true);
        await File.WriteAllTextAsync(
            fixture.PathName,
            environment.Replace("FILESYSTEM_URL=https://localhost/files/", "FILESYSTEM_URL=" + configured, StringComparison.Ordinal)
                + "\nAPP_URL=https://app.example.com\nTENANCY_CENTRAL_HOSTS=admin.example.com\n",
            TestContext.Current.CancellationToken).ConfigureAwait(true);
        var services = TenancyServices.Build(configure: collection =>
        {
            collection.AddSingleton(ApplicationOptions.Load(fixture.PathName));
            collection.AddSingleton<Clock>();
            new FilesystemServiceProvider().Register(collection);
            collection.AddKeyedSingleton("local", driver ?? new MemoryStorage());
        });
        await using var lifetime = services.ConfigureAwait(true);
        var tenancy = services.GetRequiredService<ITenancy>();
        Task WithDisk(IServiceProvider provider) => test(provider.GetRequiredService<FilesystemManager>().Disk());
        await (tenant is null ? tenancy.RunCentralAsync(WithDisk) : tenancy.RunAsync(tenant, WithDisk)).ConfigureAwait(true);
    }

    private static async Task PutAsync(StorageDisk disk)
    {
        using var content = new MemoryStream(Encoding.UTF8.GetBytes("content"));
        await disk.PutAsync("a.txt", content, Visibility.Public, TestContext.Current.CancellationToken).ConfigureAwait(true);
    }

    private static async Task AssertOpensAsync(StorageDisk disk, Uri url)
    {
        var stream = await disk.OpenUrlAsync(url, TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.NotNull(stream);
        await stream.DisposeAsync().ConfigureAwait(true);
    }

    private sealed class ExternalStore : IFilesystemDriver
    {
        public Uri? TemporaryUrl(string path, DateTimeOffset expiresAt) => new("https://store.example.net/" + path);

        public Task PutAsync(string path, Stream content, Visibility visibility, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Stream?> GetAsync(string path, bool publicOnly, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> DeleteAsync(string path, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
