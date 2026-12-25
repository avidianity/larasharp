using Larasharp.Framework.Filesystem.Contracts;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Filesystem;

public sealed class FilesystemManager(
    IServiceProvider services,
    ApplicationOptions options,
    Clock clock,
    IIsolationScope? isolationScope = null)
{
    public StorageDisk Disk(string? name = null)
    {
        name ??= options.Storage.Disk;
        var driver = services.GetRequiredKeyedService<IFilesystemDriver>(name);
        var otherDisk = name == options.Storage.Disk ? null : name;
        var origin = otherDisk is null ? options.FileOrigin : new Uri(options.FileOrigin, "~" + Uri.EscapeDataString(otherDisk) + "/");
        var isolation = isolationScope ?? NullIsolationScope.Instance;
        var current = isolation.Current;
        var key = FileLinkSigner.KeyOf(options.FileKey, otherDisk, current);
        return new StorageDisk(
            driver, origin, key, clock.Now, IsolationKey.PathPrefix(current), new IsolationGuard(isolation, "storage disk"), services.GetService<IScopedApplication>());
    }
}
