using Azure.Storage.Blobs;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Filesystem.Contracts;
using Larasharp.Framework.Filesystem.Drivers;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

[assembly: Larasharp.Framework.Foundation.PackageProvider<Larasharp.Framework.Filesystem.AzureFilesystemServiceProvider>]

namespace Larasharp.Framework.Filesystem;

/// <summary>Registers the Azure Blob Storage driver under the <c>azure</c> disk name.</summary>
public sealed class AzureFilesystemServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSettings<AzureStorageOptions>();
        services.AddTelemetrySource("Azure.Core.Http");
        services.AddTelemetrySource("Azure.Storage.Blobs.*");
        services.TryAddKeyedSingleton<IFilesystemDriver>("azure", (provider, _) =>
        {
            var options = provider.GetRequiredService<AzureStorageOptions>();
            options.CheckConfiguration();
            return new AzureStorage(new BlobContainerClient(options.Connection.Reveal(), options.Container));
        });
    }
}
