using Larasharp.Framework.Filesystem.Contracts;
using Larasharp.Framework.Foundation;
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
        services.AddTransient(provider => new DriverHealthCheck<IFilesystemDriver>(DefaultDriver(provider)));
        services.AddHealthChecks().AddCheck<DriverHealthCheck<IFilesystemDriver>>("filesystem", timeout: TimeSpan.FromSeconds(5));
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

    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        DriverLifecycle.InitializeAsync(DefaultDriver(services), cancellationToken);

    private static IFilesystemDriver DefaultDriver(IServiceProvider services) =>
        services.GetRequiredKeyedService<IFilesystemDriver>(services.GetRequiredService<ApplicationOptions>().Storage.Disk);
}
