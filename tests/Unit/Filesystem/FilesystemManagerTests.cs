using Larasharp.Framework.Filesystem.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Filesystem.Drivers;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Filesystem;

public sealed class FilesystemManagerTests
{
    [Fact]
    public async Task NamedDisksIsolateContentsAndDownloadSignatures()
    {
        using var fixture = new Fixture();
        var services = new ServiceCollection();
        services.AddSingleton(fixture.Config);
        services.AddSingleton(fixture.Clock);
        var module = new FilesystemServiceProvider();
        module.Register(services);
        services.AddFilesystemDriver<MemoryStorage>(fixture.Config.Storage.Disk);
        var backend = new RetryDisk();
        services.AddKeyedSingleton<IFilesystemDriver>("scratch", backend);
        using var provider = services.BuildServiceProvider();
        var token = TestContext.Current.CancellationToken;
        await module.BootAsync(provider, token);
        using var scope = provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<FilesystemManager>();
        var disk = scope.ServiceProvider.GetRequiredService<StorageDisk>();
        using var input = new MemoryStream([42]);
        await disk.PutAsync("file", input, cancellationToken: token);
        Assert.True(await manager.Disk().ExistsAsync("file", token));
        Assert.False(await manager.Disk("array").ExistsAsync("file", token));
        var scratch = manager.Disk("scratch");
        Assert.Equal(0, backend.Attempts);
        await Assert.ThrowsAsync<IOException>(() => scratch.ExistsAsync("file", token));
        Assert.False(await scratch.ExistsAsync("file", token));
        using var upload = new MemoryStream([7]);
        await scratch.PutAsync("file", upload, cancellationToken: token);
        var url = scratch.TemporaryUrl("file", TimeSpan.FromMinutes(1));
        using var download = await scratch.OpenUrlAsync(url, token);
        Assert.NotNull(download);
        Assert.Null(await disk.OpenUrlAsync(url, token));
        Assert.True(await manager.Disk("scratch").DeleteAsync("file", token));
        Assert.Equal(2, backend.Attempts);
    }

    private sealed class RetryDisk : IFilesystemDriver, IInitializable
    {
        private readonly MemoryStorage storage = new();
        internal int Attempts { get; private set; }

        public Task InitializeAsync(CancellationToken cancellationToken) =>
            ++Attempts == 1 ? Task.FromException(new IOException()) : Task.CompletedTask;

        public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken) =>
            storage.ExistsAsync(path, cancellationToken);

        public Task<bool> DeleteAsync(string path, CancellationToken cancellationToken) =>
            storage.DeleteAsync(path, cancellationToken);

        public Task<Stream?> GetAsync(string path, bool publicOnly, CancellationToken cancellationToken) =>
            storage.GetAsync(path, publicOnly, cancellationToken);

        public Task PutAsync(string path, Stream content, Visibility visibility, CancellationToken cancellationToken) =>
            storage.PutAsync(path, content, visibility, cancellationToken);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(123456)]
    public async Task MeasuresForwardOnlyDriverStreams(int length)
    {
        using var fixture = new Fixture();
        using var content = new ForwardOnlyStream(new byte[length]);
        var disk = new StorageDisk(new StreamDriver(content), fixture.Config.FileOrigin, new byte[32], fixture.Clock.Now);
        Assert.Equal(length, await disk.SizeAsync("asset", TestContext.Current.CancellationToken));
        Assert.False(content.CanRead);
    }

    private sealed class ForwardOnlyStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
    }

    private sealed class StreamDriver(Stream content) : IFilesystemDriver
    {
        public Task<Stream?> GetAsync(string path, bool publicOnly, CancellationToken cancellationToken) =>
            Task.FromResult<Stream?>(content);

        public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<bool> DeleteAsync(string path, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task PutAsync(string path, Stream content, Visibility visibility, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
