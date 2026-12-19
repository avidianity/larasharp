using Larasharp.Platform.Cache;
using Larasharp.Platform.Configuration;
using Larasharp.Platform.Filesystem;
using Xunit;

namespace Larasharp.Tests.Unit.Filesystem;

public sealed class SafetyTests
{
    [Fact]
    public void SelectionRejectsMissingDependenciesAndKeepsFakesIsolated()
    {
        var drivers = new DriverSelection("array", "azure");
        Assert.Same(drivers.Store(), drivers.Store("array"));
        Assert.NotSame(drivers.Store(), new DriverSelection("array", "azure").Store());
        Assert.IsType<NullCache>(drivers.Store("null"));
        Assert.Throws<InvalidOperationException>(() => drivers.Store("redis"));
        Assert.Throws<InvalidOperationException>(() => drivers.Store("database"));
        Assert.Throws<InvalidOperationException>(() => drivers.Store("missing"));
        Assert.Throws<InvalidOperationException>(() => drivers.Disk());
        Assert.Throws<InvalidOperationException>(() => drivers.Disk("local"));
        Assert.Throws<InvalidOperationException>(() => drivers.Disk("missing"));
    }

    [Fact]
    public async Task LocalStorageRejectsLinksAndPreservesPreviousFileOnInterruptedWrite()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var drivers = new DriverSelection("array", "local") { LocalDirectory = root.FullName };
            var disk = new StorageDisk(drivers.Disk(), new Uri("https://example.org/"), new byte[32],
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
