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
        services.AddFilesystemDriver<MemoryStorage>("scratch");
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
        Assert.False(await scratch.ExistsAsync("file", token));
        var url = scratch.TemporaryUrl("file", TimeSpan.FromMinutes(1));
        Assert.Null(await disk.OpenUrlAsync(url, token));
    }
}
