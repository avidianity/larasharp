using Larasharp.Framework.Configuration;

namespace Larasharp.App.Config;

internal static class FilesystemsConfig
{
    internal static void Configure(ApplicationOptionsBuilder config, Env env)
    {
        config.Storage = new StorageOptions(
            Disk: env.String("FILESYSTEM_DISK", config.Storage.Disk))
        {
            Shared = env.Bool("FILESYSTEM_SHARED", config.Storage.Shared),
        };

        config.FileOrigin = env.Uri("FILESYSTEM_URL", config.FileOrigin);
        config.AzureConnection = env.OptionalSecret("AZURE_STORAGE_CONNECTION", config.AzureConnection);
        config.AzureContainer = env.OptionalString("AZURE_STORAGE_CONTAINER", config.AzureContainer);

        config.Section("filesystems", new()
        {
            ["default"] = config.Storage.Disk,
            ["disks"] = new ConfigMap
            {
                ["local"] = new ConfigMap
                {
                    ["driver"] = "local",
                    ["root"] = "storage/app",
                    ["url"] = config.FileOrigin.AbsoluteUri,
                },
                ["azure"] = new ConfigMap
                {
                    ["driver"] = "azure",
                    ["connection"] = config.AzureConnection,
                    ["container"] = config.AzureContainer,
                },
            },
        });
    }
}
