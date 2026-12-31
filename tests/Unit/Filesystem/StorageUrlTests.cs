using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Filesystem.Drivers;
using Xunit;

namespace Larasharp.Tests.Unit.Filesystem;

public sealed class StorageUrlTests
{
    private const string Origin = "https://example.org/files/";

    private static StorageDisk Disk(string origin = Origin) =>
        new(new MemoryStorage(), new Uri(origin), new byte[32], () => DateTimeOffset.UnixEpoch);

    [Theory]
    [InlineData("http://example.org/files/")]
    [InlineData("https://example.org/files")]
    [InlineData(Origin + "?tenant=1")]
    [InlineData(Origin + "#file")]
    [InlineData("https://user@example.org/files/")]
    public void RequiresPlainHttpsDirectory(string origin) =>
        Assert.Throws<ArgumentException>(nameof(origin), () => Disk(origin));

    [Theory]
    [InlineData("report")]
    [InlineData("https://example.org/other/report")]
    [InlineData(Origin)]
    [InlineData(Origin + "a//b")]
    [InlineData(Origin + "bad%20name")]
    [InlineData(Origin + "report#part")]
    [InlineData(Origin + "~report")]
    [InlineData(Origin + "report?expires=100")]
    [InlineData(Origin + "report?until=100&signature=x")]
    [InlineData(Origin + "report?expires=invalid&signature=x")]
    public async Task RejectsInvalidUrlsEvenForPublicFiles(string address)
    {
        var disk = Disk();
        var token = TestContext.Current.CancellationToken;
        using var content = new MemoryStream([1]);
        await disk.PutAsync("report", content, Visibility.Public, token);
        using var result = await disk.OpenUrlAsync(new Uri(address, UriKind.RelativeOrAbsolute), token);
        Assert.Null(result);
    }

    [Fact]
    public void EnforcesPathLengthAndPreservesAllowedPunctuation()
    {
        var disk = Disk();
        var path = "a-b_c." + new string('x', 1018);
        Assert.Equal(Origin + path, disk.Url(path).AbsoluteUri);
        Assert.Throws<ArgumentException>("path", () => disk.Url(path + "x"));
    }

    [Fact]
    public void RejectsNullDependenciesAndRelativeOrigin()
    {
        var key = new byte[32];
        var origin = new Uri(Origin);
        Assert.Throws<ArgumentNullException>("backend", () => new StorageDisk(null!, origin, key, () => DateTimeOffset.UnixEpoch));
        Assert.Throws<ArgumentNullException>("origin", () => new StorageDisk(new MemoryStorage(), null!, key, () => DateTimeOffset.UnixEpoch));
        Assert.Throws<ArgumentNullException>("clock", () => new StorageDisk(new MemoryStorage(), origin, key, null!));
        Assert.Throws<ArgumentException>("origin", () => new StorageDisk(new MemoryStorage(), new Uri("/files/", UriKind.Relative), key, () => DateTimeOffset.UnixEpoch));
    }

    [Fact]
    public async Task OpenUrlAsyncPreservesConfiguredOriginPortForScopedHosts()
    {
        var key = new byte[32];
        var origin = new Uri("https://files.example.org:8443/files/");
        var disk = new StorageDisk(
            new MemoryStorage(),
            origin,
            key,
            () => DateTimeOffset.UnixEpoch,
            pathPrefix: "tenant-1",
            guard: null,
            host: new RewritingScopedHost("acme.example.org"));
        var token = TestContext.Current.CancellationToken;
        using var payload = new MemoryStream([7, 8, 9]);
        await disk.PutAsync("report", payload, Visibility.Private, token);

        var signed = disk.TemporaryUrl("report", TimeSpan.FromMinutes(5));
        Assert.Equal("acme.example.org", signed.Host);
        Assert.Equal(443, signed.Port);

        var opened = await disk.OpenUrlAsync(signed, token);
        Assert.NotNull(opened);
        await using (opened.ConfigureAwait(true))
            Assert.Equal(7, opened.ReadByte());
    }

    private sealed class RewritingScopedHost(string host) : Larasharp.Framework.Foundation.Contracts.IScopedApplication
    {
        public string MigrationFolder => "tenants";
        public string MigrateCommand => "tenancy:migrate";
        public string MigrationNextStep => "Run tenancy:migrate.";
        public bool HasHost => true;
        public Uri Apply(Uri address, bool isOwn) => new UriBuilder(address) { Host = host, Port = -1 }.Uri;
        public Uri ApplyToLink(Uri address, bool isOwn) => new UriBuilder(address) { Host = host, Port = -1 }.Uri;
        public string? ExplainMissingScope(string command) => null;
    }
}
