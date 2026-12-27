using Larasharp.Framework.Filesystem.Contracts;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Filesystem.Drivers;
using Larasharp.Tests.Support.Core;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Xunit;

namespace Larasharp.Tests.Unit.Filesystem;

public sealed class FilesystemReadinessTests
{
    [Fact]
    public async Task ProbesOnlyDefaultDiskWithoutRecreatingMissingDirectory()
    {
        using var fixture = new Fixture();
        var path = Path.Combine(fixture.Root, "files");
        var services = new ServiceCollection();
        services.AddSingleton(fixture.Config);
        services.AddLogging();
        new FilesystemServiceProvider().Register(services);
        services.AddKeyedSingleton<IFilesystemDriver>(fixture.Config.Settings.Get<StorageOptions>().Disk, new LocalStorage(path));
        services.AddKeyedSingleton<IFilesystemDriver>("unused", (_, _) => throw new InvalidOperationException());
        using var provider = services.BuildServiceProvider();
        var checks = provider.GetRequiredService<HealthCheckService>();
        var token = TestContext.Current.CancellationToken;
        var healthy = await checks.CheckHealthAsync(token);
        Assert.Equal(HealthStatus.Healthy, healthy.Entries["filesystem"].Status);
        Assert.Empty(Directory.EnumerateFileSystemEntries(path));
        Directory.Delete(path);
        var failed = await checks.CheckHealthAsync(token);
        Assert.Equal(HealthStatus.Unhealthy, failed.Entries["filesystem"].Status);
        Assert.Equal("The storage folder of the local disk is missing, or it is a link.", failed.Entries["filesystem"].Description);
        Assert.False(Directory.Exists(path));
    }
}
