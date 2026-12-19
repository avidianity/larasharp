using Larasharp.Framework.Cache;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Testing;
using Xunit;

namespace Larasharp.Tests.Unit.Testing;

public sealed class DriverFakeTests
{
    [Fact]
    public async Task CacheAssertionsRetainWriteHistoryAfterRemoval()
    {
        var fake = new CacheFake();
        var store = new CacheStore(fake, "test", () => DateTimeOffset.UnixEpoch);
        fake.AssertNothingPut();
        await store.PutAsync("id", "value", TimeSpan.FromSeconds(1));
        Assert.Throws<InvalidOperationException>(fake.AssertNothingPut);
        Assert.Throws<InvalidOperationException>(() => fake.AssertForgotten("id"));
        Assert.Throws<InvalidOperationException>(() => fake.AssertPut("id", "different"));
        Assert.True(await store.ForgetAsync("id"));
        Assert.Null(await store.GetAsync("id"));
        fake.AssertPut("id", "value");
        fake.AssertForgotten("id");
    }

    [Fact]
    public async Task FilesystemAssertionsReflectCurrentStateAndPreserveVisibility()
    {
        var fake = new FilesystemFake();
        var disk = new StorageDisk(fake, new Uri("https://example.org/"), new byte[32], () => DateTimeOffset.UnixEpoch);
        var token = TestContext.Current.CancellationToken;
        using var content = new MemoryStream([42]);
        await disk.PutAsync("file", content, cancellationToken: token);
        await fake.AssertExistsAsync("file", token);
        Assert.Null(await disk.OpenUrlAsync(disk.Url("file"), token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fake.AssertMissingAsync("file", token));
        Assert.True(await disk.DeleteAsync("file", token));
        await fake.AssertMissingAsync("file", token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fake.AssertExistsAsync("file", token));
    }
}
