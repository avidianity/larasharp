using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Filesystem;

/// <summary>The connection and container of the Azure Blob Storage disk.</summary>
public sealed record AzureStorageOptions(Secret? Connection, string? Container) : ISettings<AzureStorageOptions>
{
    public static string Section => "filesystem.azure";

    public static AzureStorageOptions Read(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        return new(env.OptionalSecret("AZURE_STORAGE_CONNECTION"), env.OptionalString("AZURE_STORAGE_CONTAINER"));
    }

    public void Check(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.GetRequiredService<StorageOptions>().Disk != "azure")
            return;
        if (Connection is null || Connection.IsEmpty)
            throw SettingsError.Missing("AZURE_STORAGE_CONNECTION");
        if (string.IsNullOrWhiteSpace(Container))
            throw SettingsError.Missing("AZURE_STORAGE_CONTAINER");
    }
}
