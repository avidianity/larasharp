using Larasharp.Framework.Filesystem.Contracts;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Support;
using System.Security.Cryptography;
using System.Text;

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
        var key = Convert.FromHexString(options.FileKey.Reveal());
        var origin = options.FileOrigin;
        if (name != options.Storage.Disk)
        {
            key = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(name));
            origin = new Uri(origin, "~" + Uri.EscapeDataString(name) + "/");
        }
        var isolation = isolationScope ?? NullIsolationScope.Instance;
        var current = isolation.Current;
        if (current is not null)
            key = IsolationKey.DeriveKey(key, current);
        return new StorageDisk(
            driver, origin, key, clock.Now, IsolationKey.PathPrefix(current), new IsolationGuard(isolation, "storage disk"), services.GetService<IScopedApplication>());
    }
}
