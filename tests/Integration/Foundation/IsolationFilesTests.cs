using Azure.Storage.Blobs;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Filesystem.Contracts;
using Larasharp.Framework.Filesystem.Drivers;
using Larasharp.Framework.Foundation;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Queue;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Integration.Foundation;

/// <summary>Uses the same path in two isolation scopes on every file driver.</summary>
[Trait("Category", "Integration")]
public sealed class IsolationFilesTests
{
    private const string SamePath = "invoices/1.txt";
    private readonly SwitchedScope scope = new();

    public static bool AzureEnabled => Environment.GetEnvironmentVariable("DRIVER_AZURE") is not null;

    [Fact]
    public Task MemoryFilesStayInTheirScope() => FilesStayInTheirScopeAsync(new MemoryStorage());

    [Fact]
    public async Task LocalFilesStayInTheirScope()
    {
        using var workspace = new TempWorkspace("isolation-");
        await FilesStayInTheirScopeAsync(new LocalStorage(workspace.PathOf("files")));
    }

    [Fact(Skip = "Requires disposable Blob service", SkipUnless = nameof(AzureEnabled))]
    public async Task AzureFilesStayInTheirScope()
    {
        var container = new BlobContainerClient(Environment.GetEnvironmentVariable("DRIVER_AZURE"), "scope" + Guid.NewGuid().ToString("N"));
        await container.CreateAsync(cancellationToken: Harness.Token);
        try
        {
            await FilesStayInTheirScopeAsync(new AzureStorage(container));
        }
        finally
        {
            await container.DeleteAsync(cancellationToken: Harness.Token);
        }
    }

    private async Task FilesStayInTheirScopeAsync(IFilesystemDriver driver)
    {
        using var fixture = new Fixture();
        var config = fixture.Config;
        var services = new ServiceCollection().AddKeyedSingleton(config.Storage.Disk, driver).BuildServiceProvider();
        await using var lifetime = services.ConfigureAwait(true);
        var manager = new FilesystemManager(services, config, fixture.Clock, scope);
        string?[] scopes = [null, "tenant-a", "tenant-b"];
        List<Uri> links = [];

        foreach (var current in scopes)
        {
            var disk = DiskOf(manager, current);
            Assert.False(await disk.ExistsAsync(SamePath, Harness.Token).ConfigureAwait(true));
            Assert.False(await disk.DeleteAsync(SamePath, Harness.Token).ConfigureAwait(true));
            using var content = new MemoryStream(Encoding.UTF8.GetBytes(current ?? "central"));
            await disk.PutAsync(SamePath, content, Visibility.Private, Harness.Token).ConfigureAwait(true);
            links.Add(disk.TemporaryUrl(SamePath, TimeSpan.FromMinutes(5)));
        }

        for (var owner = 0; owner < scopes.Length; owner++)
        {
            for (var reader = 0; reader < scopes.Length; reader++)
            {
                var opened = await ReadAsync(DiskOf(manager, scopes[reader]), links[owner]).ConfigureAwait(true);
                Assert.Equal(owner == reader ? scopes[owner] ?? "central" : null, opened);
            }
        }

        Assert.True(await DiskOf(manager, "tenant-a").DeleteAsync(SamePath, Harness.Token).ConfigureAwait(true));
        Assert.Equal("tenant-b", await ReadAsync(DiskOf(manager, "tenant-b"), links[2]).ConfigureAwait(true));
        Assert.Equal("central", await ReadAsync(DiskOf(manager, null), links[0]).ConfigureAwait(true));
    }

    private StorageDisk DiskOf(FilesystemManager manager, string? current)
    {
        scope.Current = current;
        return manager.Disk();
    }

    private static async Task<string?> ReadAsync(StorageDisk disk, Uri link)
    {
        var content = await disk.OpenUrlAsync(link, Harness.Token).ConfigureAwait(true);
        if (content is null)
            return null;
        using var reader = new StreamReader(content);
        return await reader.ReadToEndAsync(Harness.Token).ConfigureAwait(true);
    }
}
