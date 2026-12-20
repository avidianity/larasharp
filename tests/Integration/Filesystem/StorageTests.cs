using Larasharp.Framework.Filesystem.Contracts;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Filesystem.Drivers;
using Azure.Storage.Blobs;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Xunit;

namespace Larasharp.Tests.Integration.Filesystem;

public sealed class StorageTests
{
    [Fact]
    public async Task FakeContract() => await Contract(new MemoryStorage());

    [Fact(DisplayName = "LS-006__local_storage")]
    public async Task LocalContract()
    {
        var root = Directory.CreateTempSubdirectory("disk with spaces ");
        try
        {
            await Contract(new LocalStorage(root.FullName));
            Assert.Empty(root.GetFileSystemInfos());
        }
        finally
        {
            root.Delete(true);
        }
    }

    public static bool AzureEnabled => Environment.GetEnvironmentVariable("DRIVER_AZURE") != null;

    [Trait("Category", "Integration")]
    [Fact(Skip = "Requires disposable Blob service", SkipUnless = nameof(AzureEnabled))]
    public async Task AzureContract()
    {
        var container = new BlobContainerClient(Environment.GetEnvironmentVariable("DRIVER_AZURE"),
            "test" + Guid.NewGuid().ToString("N"));
        var token = TestContext.Current.CancellationToken;
        var storage = new AzureStorage(container);
        var context = new HealthCheckContext();
        Assert.Equal(HealthStatus.Unhealthy, (await storage.CheckHealthAsync(context, token)).Status);
        await container.CreateAsync(cancellationToken: token);
        try
        {
            Assert.Equal(HealthStatus.Healthy, (await storage.CheckHealthAsync(context, token)).Status);
            await Contract(storage);
            var anonymous = new BlobContainerClient(container.Uri);
            var denial = await Assert.ThrowsAsync<Azure.RequestFailedException>(() =>
                anonymous.GetPropertiesAsync(cancellationToken: token));
            Assert.True(denial.Status is 401 or 403 or 404);
        }
        finally
        {
            await container.DeleteAsync(cancellationToken: token);
        }
    }

    private static async Task Contract(IFilesystemDriver backend)
    {
        var now = DateTimeOffset.UnixEpoch;
        var disk = new StorageDisk(backend, new Uri("https://example.org/files/"), new byte[32], () => now);
        var path = StorageDisk.GeneratePath("inbox");
        Assert.StartsWith("inbox/", path, StringComparison.Ordinal);
        Assert.NotEqual(path, StorageDisk.GeneratePath("inbox"));
        foreach (var invalid in new[] { "../x", "a/../x", "/x", @"a\b", "C:/x", "%2e%2e/x", "a//b", "." })
        {
            await Assert.ThrowsAsync<ArgumentException>(() => disk.ExistsAsync(invalid)).ConfigureAwait(true);
        }

        using var input = new MemoryStream([1, 2, 3]);
        await disk.PutAsync(path, input).ConfigureAwait(true);
        Assert.True(await disk.ExistsAsync(path).ConfigureAwait(true));
        Assert.Equal(3, await disk.SizeAsync(path).ConfigureAwait(true));
        Assert.True(await disk.CopyAsync(path, "copy").ConfigureAwait(true));
        Assert.Null(await disk.OpenUrlAsync(disk.Url("copy")).ConfigureAwait(true));
        Assert.True(await disk.DeleteAsync("copy").ConfigureAwait(true));
        await Assert.ThrowsAsync<ArgumentException>(() => disk.MoveAsync(path, path)).ConfigureAwait(true);
        var url = disk.Url(path);
        Assert.Null(await disk.OpenUrlAsync(url).ConfigureAwait(true));
        Assert.Null(await disk.OpenUrlAsync(new Uri("https://example.org/files/a//b")).ConfigureAwait(true));
        var signed = disk.TemporaryUrl(path, TimeSpan.FromMinutes(1));
        using var download = await disk.OpenUrlAsync(signed).ConfigureAwait(true);
        Assert.NotNull(download);
        Assert.True(download.CanSeek);
        Assert.Equal(3, download.Length);
        Assert.Equal(0, download.Position);
        Assert.Equal(2, download.Seek(-1, SeekOrigin.End));
        Assert.Equal(3, download.ReadByte());
        Assert.Equal(0, download.Seek(0, SeekOrigin.Begin));
        Assert.Equal(1, download.ReadByte());
        var invalidSeek = Record.Exception(() => download.Seek(-2, SeekOrigin.Current));
        Assert.True(invalidSeek is IOException or ArgumentException);
        download.Position = 0;
        using var output = new MemoryStream();
        await download.CopyToAsync(output, TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.Equal(new byte[] { 1, 2, 3 }, output.ToArray());
        Assert.Null(await disk.OpenUrlAsync(new Uri(signed + "0")).ConfigureAwait(true));
        now += TimeSpan.FromMinutes(1);
        Assert.Null(await disk.OpenUrlAsync(signed).ConfigureAwait(true));
        using var replacement = new MemoryStream([4, 5, 6]);
        await disk.PutAsync(path, replacement, Visibility.Public).ConfigureAwait(true);
        using var accessible = await disk.OpenUrlAsync(url).ConfigureAwait(true);
        Assert.NotNull(accessible);
        Assert.Equal(4, accessible.ReadByte());
        Assert.Equal(-1, download.ReadByte());
        Assert.True(await disk.MoveAsync(path, "moved").ConfigureAwait(true));
        using var moved = await disk.OpenUrlAsync(disk.Url("moved")).ConfigureAwait(true);
        Assert.NotNull(moved);
        Assert.Equal(4, moved.ReadByte());
        Assert.True(await disk.DeleteAsync("moved").ConfigureAwait(true));
        Assert.Null(await disk.SizeAsync(path).ConfigureAwait(true));
        Assert.False(await disk.CopyAsync(path, "missing").ConfigureAwait(true));
        Assert.False(await disk.DeleteAsync(path).ConfigureAwait(true));
        Assert.False(await disk.ExistsAsync(path).ConfigureAwait(true));
        Assert.Null(await disk.GetAsync(path).ConfigureAwait(true));
    }
}
