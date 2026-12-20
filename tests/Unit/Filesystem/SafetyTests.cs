using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Filesystem.Drivers;
using Larasharp.Tests.Support.Core;
using Larasharp.Framework.Filesystem;
using Xunit;

namespace Larasharp.Tests.Unit.Filesystem;

public sealed class SafetyTests
{
    [Fact]
    public void SelectionRejectsMissingDependenciesAndKeepsFakesIsolated()
    {
        using var fixture = new Fixture();
        var services = new ServiceCollection();
        services.AddSingleton(fixture.Config);
        services.AddSingleton(fixture.Clock);
        new CacheServiceProvider().Register(services);
        new FilesystemServiceProvider().Register(services);
        using var provider = services.BuildServiceProvider();
        using var other = services.BuildServiceProvider();
        var memory = provider.GetRequiredKeyedService<ICacheDriver>("array");
        Assert.Same(memory, provider.GetRequiredKeyedService<ICacheDriver>("array"));
        Assert.NotSame(memory, other.GetRequiredKeyedService<ICacheDriver>("array"));
        Assert.IsType<NullCache>(provider.GetRequiredKeyedService<ICacheDriver>("null"));
        using var scope = provider.CreateScope();
        var cache = scope.ServiceProvider.GetRequiredService<CacheManager>();
        var files = scope.ServiceProvider.GetRequiredService<FilesystemManager>();
        Assert.Throws<InvalidOperationException>(() => cache.Store("redis"));
        Assert.Throws<InvalidOperationException>(() => cache.Store("database"));
        Assert.Throws<InvalidOperationException>(() => cache.Store("missing"));
        Assert.Throws<InvalidOperationException>(() => files.Disk("azure"));
        Assert.Throws<InvalidOperationException>(() => files.Disk("local"));
        Assert.Throws<InvalidOperationException>(() => files.Disk("missing"));
    }

    [Fact]
    public async Task LocalStorageRejectsLinksAndPreservesPreviousFileOnInterruptedWrite()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var disk = new StorageDisk(new LocalStorage(root.FullName), new Uri("https://example.org/"), new byte[32],
                () => DateTimeOffset.UnixEpoch);
            using var original = new MemoryStream([42]);
            await disk.PutAsync("file", original, cancellationToken: TestContext.Current.CancellationToken);
            using var interrupted = new MemoryStream([7]);
            using var source = new CancellationTokenSource();
            await source.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                disk.PutAsync("file", interrupted, Visibility.Public, source.Token));
            using var result = await disk.GetAsync("file", TestContext.Current.CancellationToken);
            Assert.NotNull(result);
            var bytes = new byte[1];
            await result.ReadExactlyAsync(bytes, TestContext.Current.CancellationToken);
            Assert.Equal(42, bytes[0]);
            var file = Assert.Single(root.GetFiles());
            if (!OperatingSystem.IsWindows())
            {
                var target = Path.Join(root.FullName, "target");
                File.Move(file.FullName, target);
                File.CreateSymbolicLink(file.FullName, target);
                await Assert.ThrowsAsync<IOException>(() => disk.GetAsync("file", TestContext.Current.CancellationToken));
                await Assert.ThrowsAsync<IOException>(() => disk.DeleteAsync("file", TestContext.Current.CancellationToken));
                Assert.True(File.Exists(target));
            }
        }
        finally
        {
            root.Delete(true);
        }
    }
}
