using Larasharp.Framework.Configuration;

namespace Larasharp.App.Config;

internal static class FilesystemsConfig
{
    internal static void Configure(ApplicationOptionsBuilder config)
    {
        config.Storage = config.Storage with
        {
            Disk = config.Env("FILESYSTEM_DISK", config.Storage.Disk)!,
        };
    }
}
