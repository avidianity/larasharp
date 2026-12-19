using Larasharp.Framework.Filesystem.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Azure.Storage.Blobs;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Filesystem;

public sealed class FilesystemServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        services.AddHealthChecks().AddCheck<FilesystemHealthCheck>("filesystem", timeout: TimeSpan.FromSeconds(5));
        services.AddScoped<FilesystemManager>();
        services.AddScoped(provider => provider.GetRequiredService<FilesystemManager>().Disk());
        services.TryAddKeyedSingleton<IFilesystemDriver, MemoryStorage>("array");
        services.TryAddKeyedSingleton<IFilesystemDriver>("local", (provider, _) =>
            new LocalStorage(Path.Combine(provider.GetRequiredService<IHostEnvironment>().ContentRootPath, "storage", "app")));
        services.TryAddKeyedSingleton<IFilesystemDriver>("azure", (provider, _) =>
        {
            var options = provider.GetRequiredService<ApplicationOptions>();
            var connection = options.AzureConnection ?? throw new InvalidOperationException("Azure storage is not configured.");
            return new AzureStorage(new BlobContainerClient(connection.Reveal(), options.AzureContainer));
        });
    }

    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var name = services.GetRequiredService<ApplicationOptions>().Storage.Disk;
        return services.GetRequiredKeyedService<IFilesystemDriver>(name) is IInitializable driver
            ? driver.InitializeAsync(cancellationToken) : Task.CompletedTask;
    }
}
