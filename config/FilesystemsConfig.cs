using Larasharp.Framework.Configuration;
using Larasharp.Framework.Filesystem;

namespace Larasharp.App.Config;

internal static class FilesystemsConfig
{
    internal static void Configure(SettingsStore settings) =>
        settings.Change<StorageOptions>((storage, env) => storage with
        {
            Disk = env.String("FILESYSTEM_DISK", storage.Disk),
        });
}
